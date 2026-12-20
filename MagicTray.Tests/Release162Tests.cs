using System.Diagnostics;
using MagicTray;
using Xunit;

namespace MagicTray.Tests;

public sealed class Release162Tests
{
    [Fact]
    public void DriverUpdateService_CameraSelection_PrefersLatestReleaseDateWhenInstalledUnknown()
    {
        var unknownCam = new DriverComponent(76, "LuxvisionsCameraDrv", "Camera", "0", string.Empty, AppName: "HonorCamera");
        var candidates = new[]
        {
            new DriverUpdate(unknownCam, "1.5.5279.389", "", "https://example.com/15", 0, null, "2023-10-24", false, "Camera 1.5.5279.389"),
            new DriverUpdate(unknownCam, "1.0.0.5", "", "https://example.com/1005", 0, null, "2024-06-14", false, "HonorCamera 1.0.0.5"),
            new DriverUpdate(unknownCam, "1.0.0.38", "", "https://example.com/1038", 0, null, "2025-10-28", false, "Camera 1.0.0.38")
        };

        var best = DriverUpdateService.SelectBestPackageForComponent(candidates);
        Assert.Equal("1.0.0.38", best.Version);
    }

    [Fact]
    public void CameraMuteController_NormalizeDottedFileVersion_ParsesCommaAndDotFormats()
    {
        Assert.Equal("1.0.0.38", CameraMuteController.NormalizeDottedFileVersion("1, 0, 0, 38"));
        Assert.Equal("1.0.0.38", CameraMuteController.NormalizeDottedFileVersion("1.0.0.38"));
        Assert.Equal("10.0.26100.10248", CameraMuteController.NormalizeDottedFileVersion("10.0.26100.10248 (WinBuild.160101.0800)"));
        Assert.Null(CameraMuteController.NormalizeDottedFileVersion("0.0.0.0"));
        Assert.Null(CameraMuteController.NormalizeDottedFileVersion(null));

        string sampleTable = "Sample_CameraExtensionMft\0SystemProductName\0FMI-XX\0BRI-XX\0FRI-GXXXA\0BRN-FXXC\0DRA-XX\0MRA-XXX-PCB\0";
        byte[] sampleBytes = System.Text.Encoding.Unicode.GetBytes(sampleTable);
        var extracted = CameraMuteController.ExtractMultipinAllowlistedModelsFromBinary(sampleBytes, out bool anchorFound);
        Assert.True(anchorFound);
        Assert.Equal(["FMI-XX", "BRI-XX", "FRI-GXXXA", "BRN-FXXC", "DRA-XX", "MRA-XXX-PCB"], extracted);
        Assert.False(CameraMuteController.IsMultipinModelAllowlisted("FRI-HXX", extracted));
        Assert.True(CameraMuteController.IsMultipinModelAllowlisted("FRI-GXXXA", extracted));
        Assert.Equal("FRI-GXXXA", CameraMuteController.ResolveRecommendedMultipinModel("FRI-HXX", extracted, fallbackToFirstWhenUnmatched: false));
        Assert.Null(CameraMuteController.ResolveRecommendedMultipinModel("UNKNOWN-99", extracted, fallbackToFirstWhenUnmatched: false));
        Assert.Equal("FMI-XX", CameraMuteController.ResolveRecommendedMultipinModel("UNKNOWN-99", extracted, fallbackToFirstWhenUnmatched: true));

        Assert.Equal(
            @"##?#USB#VID_5858&PID_137A&MI_00#7&27063b08&0&0000",
            CameraMuteController.ExtractDeviceInterfacePrefix(@"##?#USB#VID_5858&PID_137A&MI_00#7&27063b08&0&0000#{e5323777-f976-4f5b-9b55-b94699c46e44}"));
        Assert.Null(CameraMuteController.ExtractDeviceInterfacePrefix("Properties"));

        Assert.True(CameraMuteController.ShouldWriteExplicitMultipinChain([], platformDmftEnabled: true));
        Assert.True(CameraMuteController.ShouldWriteExplicitMultipinChain(null, platformDmftEnabled: false));
        Assert.True(CameraMuteController.ShouldWriteExplicitMultipinChain(
            [CameraMuteController.PlatformDmftClsid, "{679E3D4C-DD35-4970-88B5-78BBB8887206}"],
            platformDmftEnabled: true));
        Assert.False(CameraMuteController.ShouldWriteExplicitMultipinChain(
            ["{0E313280-3169-4F41-A329-9E854169634F}"],
            platformDmftEnabled: true));
    }

    [Fact]
    public void CameraSoftMuteSelfTest_DetermineVerdict_HandlesCombinedMftChainAndBios()
    {
        Assert.Equal(
            CameraSoftMuteSelfTest.CameraSoftMuteVerdict.MftChainAndBiosSpoofWorks,
            CameraSoftMuteSelfTest.DetermineVerdict(
                CameraSoftMuteSelfTest.SoftMuteStepStatus.FailedStillLive,
                CameraSoftMuteSelfTest.SoftMuteStepStatus.SkippedNotApplicable,
                CameraSoftMuteSelfTest.SoftMuteStepStatus.BlockedAccessDenied,
                CameraSoftMuteSelfTest.SoftMuteStepStatus.FailedStillLive,
                CameraSoftMuteSelfTest.SoftMuteStepStatus.PassedOnReopen));
    }

    [Fact]
    public void IntegratedGpuMonitor_AggregatesEngines_ParsesTemp_AndFormatsRow()
    {
        var samples = new (string InstanceName, double Value)[]
        {
            ("pid_100_luid_0x00000000_0x00012212_phys_0_eng_0_engtype_3D", 14.3),
            ("pid_200_luid_0x00000000_0x00012212_phys_0_eng_0_engtype_3D", 8.4),
            ("pid_300_luid_0x00000000_0x00012212_phys_0_eng_1_engtype_VideoDecode", 19.2),
            ("pid_400_luid_0x00000000_0x00012212_phys_0_eng_2_engtype_Copy", 2.0)
        };
        Assert.Equal(23, IntegratedGpuMonitor.AggregateGpuEngineUtilization(samples));
        Assert.Equal(0, IntegratedGpuMonitor.AggregateGpuEngineUtilization([("engtype_3D", 0.0)]));
        Assert.Null(IntegratedGpuMonitor.AggregateGpuEngineUtilization([]));

        Assert.Equal(43, IntegratedGpuMonitor.ParseD3dKmtTemperatureC(426));
        Assert.Null(IntegratedGpuMonitor.ParseD3dKmtTemperatureC(0));
        Assert.Null(IntegratedGpuMonitor.ParseD3dKmtTemperatureC(2000));

        var origLang = L.OverrideForTests;
        try
        {
            L.OverrideForTests = AppLanguage.Russian;
            Assert.Equal(
                $"44°C · 23% · {12.5:0.0} Вт · {1.42:0.0} ГБ",
                IntegratedGpuMonitor.FormatIntegratedGpuRow("AMD Radeon", 44, 23, 12.5, 1.42));
            Assert.Equal(
                "AMD Radeon",
                IntegratedGpuMonitor.FormatIntegratedGpuRow("AMD Radeon", null, null, null, null));
        }
        finally
        {
            L.OverrideForTests = origLang;
        }
    }

    [Fact]
    public void ToastPopup_OnPaint_DrawsVisibleTextPixelsInBothThemes()
    {
        foreach (var palette in new[] { ThemePalette.LightPaletteForTests, ThemePalette.DarkPaletteForTests })
        {
            using var toast = ToastPopup.CreateForLayoutTest(
                "MagicTray",
                "Фильтр камеры подключён.",
                icon: ToastIconKind.None,
                paletteOverride: palette);
            _ = toast.Handle;
            var (iconBounds, panelBounds) = toast.GetLayoutBoundsForTest();
            Assert.Equal(System.Drawing.Rectangle.Empty, iconBounds);
            Assert.True(toast.IsHandleCreated);
            Assert.True(panelBounds.Width > 40, $"[IsDark={palette.IsDark}] Expected non-empty text bounds width, got {panelBounds.Width}");
            Assert.True(panelBounds.Height > 8, $"[IsDark={palette.IsDark}] Expected non-empty text bounds height, got {panelBounds.Height}");

            using var bmp = toast.RenderToBitmapForTest();
            var colors = ToastPopup.ResolveColors(palette);
            int textPixels = 0;
            int xEnd = Math.Min(bmp.Width - 1, panelBounds.Right);
            int yEnd = Math.Min(bmp.Height - 1, panelBounds.Bottom);
            for (int y = Math.Max(0, panelBounds.Top); y < yEnd; y++)
            {
                for (int x = Math.Max(0, panelBounds.Left); x < xEnd; x++)
                {
                    var px = bmp.GetPixel(x, y);
                    int diff = Math.Abs(px.R - colors.Back.R) + Math.Abs(px.G - colors.Back.G) + Math.Abs(px.B - colors.Back.B);
                    if (diff > 45)
                        textPixels++;
                }
            }
            Assert.True(textPixels > 20, $"[IsDark={palette.IsDark}] Expected rendered text pixels in ToastPopup bitmap, got {textPixels}");
            toast.Close();
        }
    }

    [Fact]
    public void TrayCommandPopup_RequestSafeClose_DefersCloseWhileModalChildActive()
    {
        using var popup = TrayCommandPopup.CreateForModalGuardTest();
        _ = popup.Handle;
        popup.Show();
        Assert.NotNull(popup.SafeModalOwnerForTest);

        bool innerDisposed = true;
        bool deferredInside = false;
        popup.RunModalChildForTest(() =>
        {
            Assert.True(popup.HasActiveModalChild);
            popup.RequestSafeClose(forceEvenIfPinned: false);
            innerDisposed = popup.IsDisposed;
            deferredInside = popup.CloseDeferredAfterModalForTest;
            Assert.False(popup.Visible);
            Assert.Null(popup.SafeModalOwnerForTest);
        });

        Assert.False(innerDisposed);
        Assert.True(deferredInside);
        Assert.True(popup.IsDisposed);
    }

    [Theory]
    [InlineData(false, 0, 0, 1000, 900, false, true)]
    [InlineData(true, 0, 0, 1000, 900, false, false)]
    [InlineData(false, 1, 0, 1000, 900, false, false)]
    [InlineData(false, 0, 1, 1000, 900, false, false)]
    [InlineData(false, 0, 0, 800, 900, false, false)]
    [InlineData(false, 0, 0, 1000, 900, true, false)]
    public void TrayCommandPopup_ShouldAutoCloseFromFocusPoll_RespectsAllGuards(
        bool pinned,
        int suppressDepth,
        int modalChildDepth,
        long nowTickMs,
        long suppressUntilTickMs,
        bool isForegroundOwnedByCurrentProcess,
        bool expected)
    {
        Assert.Equal(
            expected,
            TrayCommandPopup.ShouldAutoCloseFromFocusPoll(
                pinned,
                suppressDepth,
                modalChildDepth,
                nowTickMs,
                suppressUntilTickMs,
                isForegroundOwnedByCurrentProcess));
    }

    [Fact]
    public void TrayCommandPopup_IsStandaloneProcessWindow_RecognizesMiniMonitorAndExperimentalWindows()
    {
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var panel = new Panel();
                Assert.False(TrayCommandPopup.IsStandaloneProcessWindow(panel));

                using var miniMonitor = LiveTelemetryMiniMonitorForm.CreateForLayoutTest();
                Assert.True(TrayCommandPopup.IsStandaloneProcessWindow(miniMonitor));

                using var experimental = ExperimentalFeaturesForm.CreateForLayoutTest();
                Assert.True(TrayCommandPopup.IsStandaloneProcessWindow(experimental));
            }
            catch (Exception ex)
            {
                staException = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(staException);
    }

    [Fact]
    public void AtomicFileWriter_WritesCreatesBackupAndRecoversFromCorruption()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "MagicTray_AtomicTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string targetPath = Path.Combine(tempDir, "config.json");
        string bakPath = AtomicFileWriter.GetBackupPath(targetPath);
        try
        {
            AtomicFileWriter.WriteAllTextAtomic(targetPath, "{\"v\":1}");
            Assert.True(File.Exists(targetPath));
            Assert.Equal("{\"v\":1}", AtomicFileWriter.ReadAllTextWithBackupFallback(targetPath, s => s.Contains("\"v\":")));

            AtomicFileWriter.WriteAllTextAtomic(targetPath, "{\"v\":2}");
            Assert.True(File.Exists(bakPath));
            Assert.Equal("{\"v\":1}", File.ReadAllText(bakPath));
            Assert.Equal("{\"v\":2}", File.ReadAllText(targetPath));

            // Corrupt primary file -> validator fails -> recovers v1 from .bak
            File.WriteAllText(targetPath, "{corrupt");
            string? recovered = AtomicFileWriter.ReadAllTextWithBackupFallback(targetPath, static s => s.Contains("\"v\":") && s.TrimEnd().EndsWith('}'));
            Assert.Equal("{\"v\":1}", recovered);

            // Delete primary file -> still recovers v1 from .bak
            File.Delete(targetPath);
            string? recoveredMissing = AtomicFileWriter.ReadAllTextWithBackupFallback(targetPath, static s => !string.IsNullOrWhiteSpace(s));
            Assert.Equal("{\"v\":1}", recoveredMissing);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void SafeModeService_ResolveShiftSafeStartup_AndGpuControllerPnpCodes_WorkCleanly()
    {
        Assert.False(SafeModeService.ResolveShiftSafeStartup(shiftPressed: false, isSafeMode: false));
        Assert.True(SafeModeService.ResolveShiftSafeStartup(shiftPressed: true, isSafeMode: false));
        Assert.False(SafeModeService.ResolveShiftSafeStartup(shiftPressed: true, isSafeMode: true));

        uint[] codes = [0, 10, 22, 28, 31, 43, 45, 99];
        foreach (uint code in codes)
        {
            string formatted = GpuController.FormatPnpProblemCode(code);
            Assert.False(string.IsNullOrWhiteSpace(formatted), $"Empty PnP code description for code {code}");
            if (code != 0)
                Assert.Contains(code.ToString(), formatted);
        }
    }

    [Theory]
    [InlineData(-500, 0)]
    [InlineData(0, 0)]
    [InlineData(500, 900)]
    [InlineData(900, 900)]
    [InlineData(1800, 1800)]
    [InlineData(3500, 3500)]
    [InlineData(4200, 3600)]
    public void GpuOverclockController_ClampGpuClockLimitMhz_ClampsToSafeBounds(int inputMhz, int expectedMhz)
    {
        Assert.Equal(expectedMhz, GpuOverclockController.ClampGpuClockLimitMhz(inputMhz));
    }

    [Fact]
    public void WindowLayoutProtectionService_TopologySignatureTrackingAndClamping_WorkCleanly()
    {
        string sigA = WindowLayoutProtectionService.BuildTopologySignature(
        [
            new System.Drawing.Rectangle(0, 0, 1920, 1080),
            new System.Drawing.Rectangle(1920, 0, 2560, 1600)
        ]);
        string sigB = WindowLayoutProtectionService.BuildTopologySignature(
        [
            new System.Drawing.Rectangle(1920, 0, 2560, 1600),
            new System.Drawing.Rectangle(0, 0, 1920, 1080)
        ]);
        Assert.Equal(sigA, sigB);
        Assert.Equal("none", WindowLayoutProtectionService.BuildTopologySignature([]));

        var normalBounds = new System.Drawing.Rectangle(100, 100, 800, 600);
        Assert.True(WindowLayoutProtectionService.ShouldTrackWindow(isVisible: true, isMinimized: false, "Chrome_WidgetWin_1", normalBounds));
        Assert.False(WindowLayoutProtectionService.ShouldTrackWindow(isVisible: false, isMinimized: false, "Chrome_WidgetWin_1", normalBounds));
        Assert.False(WindowLayoutProtectionService.ShouldTrackWindow(isVisible: true, isMinimized: true, "Chrome_WidgetWin_1", normalBounds));
        Assert.False(WindowLayoutProtectionService.ShouldTrackWindow(isVisible: true, isMinimized: false, "Shell_TrayWnd", normalBounds));
        Assert.False(WindowLayoutProtectionService.ShouldTrackWindow(isVisible: true, isMinimized: false, "Chrome_WidgetWin_1", new System.Drawing.Rectangle(0, 0, 80, 40)));

        var workAreas = new[] { new System.Drawing.Rectangle(0, 0, 1920, 1040) };
        var offscreen = new System.Drawing.Rectangle(3200, 1500, 900, 600);
        var clamped = WindowLayoutProtectionService.ClampRectToWorkingAreas(offscreen, workAreas);
        Assert.True(workAreas[0].Contains(clamped));
        Assert.Equal(900, clamped.Width);
        Assert.Equal(600, clamped.Height);
    }

    [Fact]
    public void CustomHotkeyManager_GetHotkeyPickerActions_CuratesClutterWhileKeepingSnipAndLegacy()
    {
        var actions = CustomHotkeyManager.GetHotkeyPickerActions();
        var ids = actions.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Contains("win_snip", ids);
        Assert.Contains("win_screenshot_clip", ids);
        Assert.DoesNotContain("wifi_toggle", ids);
        Assert.DoesNotContain("theme_toggle", ids);
        Assert.DoesNotContain("win_calc", ids);

        var withLegacy = CustomHotkeyManager.GetHotkeyPickerActions(preserveActionId: "wifi_toggle");
        Assert.Contains(withLegacy, a => string.Equals(a.Id, "wifi_toggle", StringComparison.OrdinalIgnoreCase));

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
        var bareIds = CustomHotkeyManager.GetHotkeyPickerActions(bareSupport).Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("dgpu_toggle", bareIds);
        Assert.Contains("win_snip", bareIds);
    }

    [Fact]
    public void ThemePalette_All8StylePresets_ReturnValidLightDarkColorsAndLabels()
    {
        var presets = Enum.GetValues<AppStylePreset>();
        Assert.Equal(8, presets.Length);
        foreach (var preset in presets)
        {
            string label = ThemePalette.GetStylePresetLabel(preset);
            Assert.False(string.IsNullOrWhiteSpace(label));

            var light = ThemePalette.GetPresetColors(preset, isDark: false);
            var dark = ThemePalette.GetPresetColors(preset, isDark: true);
            Assert.False(light.IsDark);
            Assert.True(dark.IsDark);
            Assert.NotEqual(light.Background.ToArgb(), light.Foreground.ToArgb());
            Assert.NotEqual(dark.Background.ToArgb(), dark.Foreground.ToArgb());
        }
    }

    [Fact]
    public void TrayIconFactory_All6Styles_AndNativePopupMenuCheckmark_RenderCleanly()
    {
        var styles = Enum.GetValues<TrayIconStyle>();
        Assert.Equal(6, styles.Length);

        var lockedList = TrayIconFactory.GetAvailableIconStyles(includeSecretUnlocked: false);
        Assert.Equal(2, lockedList.Length);
        Assert.Contains(TrayIconStyle.ClassicM, lockedList);
        Assert.Contains(TrayIconStyle.MonochromeM, lockedList);
        Assert.DoesNotContain(TrayIconStyle.Matryoshka, lockedList);
        Assert.DoesNotContain(TrayIconStyle.Panda, lockedList);
        Assert.DoesNotContain(TrayIconStyle.LibertyTorch, lockedList);
        Assert.DoesNotContain(TrayIconStyle.AscendedM, lockedList);

        var unlockedList = TrayIconFactory.GetAvailableIconStyles(includeSecretUnlocked: true);
        Assert.Equal(6, unlockedList.Length);
        Assert.Contains(TrayIconStyle.AscendedM, unlockedList);

        Assert.Equal(TrayIconStyle.ClassicM, TrayIconFactory.ResolveEffectiveIconStyle(TrayIconStyle.AscendedM, secretUnlocked: false));
        Assert.Equal(TrayIconStyle.ClassicM, TrayIconFactory.ResolveEffectiveIconStyle(TrayIconStyle.Matryoshka, secretUnlocked: false));
        Assert.Equal(TrayIconStyle.MonochromeM, TrayIconFactory.ResolveEffectiveIconStyle(TrayIconStyle.MonochromeM, secretUnlocked: false));
        Assert.Equal(TrayIconStyle.AscendedM, TrayIconFactory.ResolveEffectiveIconStyle(TrayIconStyle.AscendedM, secretUnlocked: true));
        Assert.Equal(TrayIconStyle.ClassicM, TrayIconFactory.ResolveEffectiveIconStyle((TrayIconStyle)99, secretUnlocked: true));

        foreach (var style in styles)
        {
            string label = TrayIconFactory.GetIconStyleLabel(style);
            Assert.False(string.IsNullOrWhiteSpace(label));

            using var bmpNormal = TrayIconFactory.CreatePreviewBitmap(style, TrayIconPowerVisualState.Smart, size: 32, darkOverride: true);
            using var bmpPerf = TrayIconFactory.CreatePreviewBitmap(style, TrayIconPowerVisualState.Performance, size: 32, darkOverride: true);
            using var bmpQuiet = TrayIconFactory.CreatePreviewBitmap(style, TrayIconPowerVisualState.Quiet, size: 32, darkOverride: true);
            using var bmpLight = TrayIconFactory.CreatePreviewBitmap(style, TrayIconPowerVisualState.Smart, size: 32, darkOverride: false);
            Assert.Equal(32, bmpNormal.Width);
            Assert.Equal(32, bmpNormal.Height);

            bool hasVisiblePixels = false;
            bool differsInPerfMode = false;
            bool differsByTheme = false;
            bool differsInQuietMode = false;
            for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++)
            {
                var pxN = bmpNormal.GetPixel(x, y);
                var pxP = bmpPerf.GetPixel(x, y);
                var pxQ = bmpQuiet.GetPixel(x, y);
                var pxL = bmpLight.GetPixel(x, y);
                if (pxN.A > 20)
                    hasVisiblePixels = true;
                if (pxN.ToArgb() != pxP.ToArgb())
                    differsInPerfMode = true;
                if (pxN.ToArgb() != pxQ.ToArgb())
                    differsInQuietMode = true;
                if (pxN.ToArgb() != pxL.ToArgb())
                    differsByTheme = true;
            }
            Assert.True(hasVisiblePixels, $"Style {style} preview rendered blank bitmap.");
            if (style == TrayIconStyle.MonochromeM)
                Assert.True(differsByTheme, "MonochromeM must invert between dark and light taskbar themes.");
            else
                Assert.True(differsInPerfMode, $"Style {style} must visually react to Performance/HUNTER mode.");
            if (style == TrayIconStyle.ClassicM)
                Assert.True(differsInQuietMode, "ClassicM must distinguish Quiet (green) from Smart (cyan).");
        }

        using var menu = new NativePopupMenu();
        menu.AddItem("Active option", null, @checked: true);
        Assert.Equal(1, menu.ItemCount);
        Assert.True(menu.OwnedBitmapCount >= 1);
    }

    [Fact]
    public void TrayMenuVisibility_ParseQuickHeaderIds_EnforcesMaxCapDeduplicatesAndFiltersUnknown()
    {
        Assert.True(TrayMenuVisibility.QuickHeaderOptions.Length >= 20);
        var defaults = TrayMenuVisibility.ParseQuickHeaderIds(null);
        Assert.Equal(5, defaults.Count);

        var ordered = TrayMenuVisibility.ParseQuickHeaderIds("apps_uninstall,open_deck,profiles");
        Assert.Equal(["apps_uninstall", "open_deck", "profiles"], ordered);

        var parsed = TrayMenuVisibility.ParseQuickHeaderIds(
            "open_deck, unknown_xyz, profiles, OPEN_DECK, power_mode, dgpu_toggle, charge_limit, keyboard, refresh_rate");
        Assert.Equal(TrayMenuVisibility.MaxQuickHeaderIcons, parsed.Count);
        Assert.DoesNotContain("unknown_xyz", parsed, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(6, parsed.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void ThemePaletteAndTrayIconFactory_StyleAndIconLabels_AreTrademarkFreeAcrossLanguages()
    {
        string[] forbidden =
        [
            "Cyberpunk", "Matrix", "Portal", "Arc Reactor",
            "Киберпанк", "Матрица", "Портал", "Энергореактор",
            "黑客帝国", "传送门", "方舟反应堆", "赛博"
        ];
        var orig = L.OverrideForTests;
        try
        {
            foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.English, AppLanguage.Chinese })
            {
                L.OverrideForTests = lang;
                foreach (var preset in Enum.GetValues<AppStylePreset>())
                {
                    string lbl = ThemePalette.GetStylePresetLabel(preset);
                    Assert.False(string.IsNullOrWhiteSpace(lbl));
                    foreach (string word in forbidden)
                        Assert.DoesNotContain(word, lbl, StringComparison.OrdinalIgnoreCase);
                }
                foreach (var style in Enum.GetValues<TrayIconStyle>())
                {
                    string lbl = TrayIconFactory.GetIconStyleLabel(style);
                    Assert.False(string.IsNullOrWhiteSpace(lbl));
                    foreach (string word in forbidden)
                        Assert.DoesNotContain(word, lbl, StringComparison.OrdinalIgnoreCase);
                }
            }
        }
        finally
        {
            L.OverrideForTests = orig;
        }
    }

    [Fact]
    public void TrayIconFactory_DrawQuickActionGlyph_RendersNonBlankForAllQuickHeaderOptions()
    {
        foreach (var opt in TrayMenuVisibility.QuickHeaderOptions)
        {
            using var bmp = new System.Drawing.Bitmap(24, 24);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.Transparent);
                TrayIconFactory.DrawQuickActionGlyph(
                    g,
                    new System.Drawing.RectangleF(3f, 3f, 18f, 18f),
                    opt.Id,
                    System.Drawing.Color.White,
                    System.Drawing.Color.DeepSkyBlue,
                    isActive: true);
            }
            bool anyPixel = false;
            for (int y = 0; y < 24 && !anyPixel; y++)
            for (int x = 0; x < 24 && !anyPixel; x++)
            {
                if (bmp.GetPixel(x, y).A > 20)
                    anyPixel = true;
            }
            Assert.True(anyPixel, $"Quick glyph '{opt.Id}' rendered blank.");
        }

        foreach (string footerId in new[] { "tray_constructor", "help_contacts", "autostart", "exit" })
        {
            using var bmp = new System.Drawing.Bitmap(24, 24);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.Transparent);
                TrayIconFactory.DrawFooterActionGlyph(
                    g,
                    new System.Drawing.RectangleF(3f, 3f, 18f, 18f),
                    footerId,
                    System.Drawing.Color.White,
                    System.Drawing.Color.DeepSkyBlue,
                    isActive: true);
            }
            bool anyPixel = false;
            for (int y = 0; y < 24 && !anyPixel; y++)
            for (int x = 0; x < 24 && !anyPixel; x++)
            {
                if (bmp.GetPixel(x, y).A > 20)
                    anyPixel = true;
            }
            Assert.True(anyPixel, $"Footer glyph '{footerId}' rendered blank.");
        }
    }

    [Fact]
    public void ThemePalette_ResolveSafeOwner_ReturnsNullForDisposedOrHiddenControl()
    {
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var owner = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Size = new System.Drawing.Size(120, 80) };
                Assert.Null(ThemePalette.ResolveSafeOwner(owner));

                owner.Show();
                Assert.Same(owner, ThemePalette.ResolveSafeOwner(owner));

                owner.Hide();
                Assert.Null(ThemePalette.ResolveSafeOwner(owner));

                owner.Show();
                owner.Close();
                owner.Dispose();
                Assert.Null(ThemePalette.ResolveSafeOwner(owner));

                using var child = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Size = new System.Drawing.Size(120, 80) };
                child.Shown += (_, _) => child.BeginInvoke(child.Close);
                _ = ThemePalette.ShowDialogSafe(child, owner);
            }
            catch (Exception ex)
            {
                staException = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(staException);
    }

    [Fact]
    public void TrayMenuVisibility_IsQuickHeaderCustomizationEnabled_AlwaysTrueForCompactMenu()
    {
        Assert.True(TrayMenuVisibility.IsQuickHeaderCustomizationEnabled());
    }

    [Fact]
    public void SafeModeService_ShouldClearCrashFlagsOnShutdown_PreservesFlagAfterRecordedCrash()
    {
        Assert.False(SafeModeService.ShouldClearCrashFlagsOnShutdown(crashRecordedInCurrentSession: true));
        Assert.True(SafeModeService.ShouldClearCrashFlagsOnShutdown(crashRecordedInCurrentSession: false));
    }

    [Fact]
    public void TrayCommandPopup_RunModalChild_AndRequestSafeClose_DoNotThrowOnDisposedPopup()
    {
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            try
            {
                var popup = TrayCommandPopup.CreateForModalGuardTest();
                popup.Show();
                popup.RunModalChildForTest(() =>
                {
                    popup.RequestSafeClose(forceEvenIfPinned: false);
                    Assert.True(popup.CloseDeferredAfterModalForTest);
                }, hideWhileOpen: false);
                Assert.True(popup.IsDisposed);

                var popup2 = TrayCommandPopup.CreateForModalGuardTest();
                popup2.Show();
                popup2.RunModalChildForTest(() =>
                {
                    popup2.Close();
                    popup2.Dispose();
                    Assert.Null(popup2.SafeModalOwnerForTest);
                }, hideWhileOpen: true);

                popup2.RequestSafeClose(forceEvenIfPinned: true);
            }
            catch (Exception ex)
            {
                staException = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(staException);
    }

    [Fact]
    public void HardwareSettings_DefaultStyledTrayMenu_IsEnabledByDefaultAndDisabledOnZero()
    {
        Assert.True(HardwareSettings.ResolveDefaultTrueFlag(null));
        Assert.True(HardwareSettings.ResolveDefaultTrueFlag(1));
        Assert.False(HardwareSettings.ResolveDefaultTrueFlag(0));
    }

    [Fact]
    public void TrayIconFactory_DrawAutostartGlyph_AndCornerCheckmark_RenderNonBlankPixels()
    {
        using var bmp = new System.Drawing.Bitmap(24, 24);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.Transparent);
            TrayIconFactory.DrawAutostartGlyph(
                g,
                new System.Drawing.RectangleF(4f, 4f, 16f, 16f),
                System.Drawing.Color.White,
                System.Drawing.Color.DeepSkyBlue,
                isActive: true);
            TrayIconFactory.DrawCornerCheckmark(
                g,
                new System.Drawing.RectangleF(0f, 0f, 24f, 24f),
                System.Drawing.Color.DeepSkyBlue,
                System.Drawing.Color.Black,
                scale: 1f);
        }

        int visible = 0;
        for (int y = 0; y < 24; y++)
        for (int x = 0; x < 24; x++)
        {
            if (bmp.GetPixel(x, y).A > 20)
                visible++;
        }
        Assert.True(visible >= 16, $"Expected visible autostart glyph + checkmark pixels, got {visible}");
    }

    [Fact]
    public void CircleToSearchService_MultiMonitorDpiScaleAndRectMapping_WorkAccurately()
    {
        Assert.Equal(1.0f, CircleToSearchService.ComputeMonitorScaleFactor(96));
        Assert.Equal(1.5f, CircleToSearchService.ComputeMonitorScaleFactor(144));
        Assert.Equal(2.0f, CircleToSearchService.ComputeMonitorScaleFactor(192));
        Assert.Equal(1.0f, CircleToSearchService.ComputeMonitorScaleFactor(48));
        Assert.Equal(3.0f, CircleToSearchService.ComputeMonitorScaleFactor(400));

        var identity = CircleToSearchService.MapClientRectToBitmapRect(
            new System.Drawing.Rectangle(100, 50, 300, 200),
            new System.Drawing.Size(2560, 1440),
            new System.Drawing.Size(2560, 1440));
        Assert.Equal(new System.Drawing.Rectangle(100, 50, 300, 200), identity);

        var scaled = CircleToSearchService.MapClientRectToBitmapRect(
            new System.Drawing.Rectangle(100, 50, 200, 100),
            new System.Drawing.Size(1920, 1080),
            new System.Drawing.Size(3840, 2160));
        Assert.Equal(new System.Drawing.Rectangle(200, 100, 400, 200), scaled);

        var clamped = CircleToSearchService.MapClientRectToBitmapRect(
            new System.Drawing.Rectangle(1800, 1000, 500, 300),
            new System.Drawing.Size(1920, 1080),
            new System.Drawing.Size(3840, 2160));
        Assert.True(clamped.Right <= 3840);
        Assert.True(clamped.Bottom <= 2160);
        Assert.True(clamped.Width > 0 && clamped.Height > 0);

        Assert.Equal(
            System.Drawing.Rectangle.Empty,
            CircleToSearchService.MapClientRectToBitmapRect(
                System.Drawing.Rectangle.Empty,
                new System.Drawing.Size(1920, 1080),
                new System.Drawing.Size(3840, 2160)));
    }

    [Fact]
    public void StyledTrayMenuPopup_SubMenuDrillDown_NavigatesInPlaceAndReturnsCleanly()
    {
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var popup = Assert.IsType<StyledTrayMenuPopup>(StyledTrayMenuPopup.CreateForLayoutTest());
                int initialHeight = popup.Height;
                Assert.Equal(0, popup.NavigationDepthForTest);

                IReadOnlyList<CapturedTrayMenuEntry> level1 =
                [
                    new("Подпункт 1", true, false, false, static () => { }, null, null),
                    new("Подпункт 2", true, false, false, static () => { }, null, null)
                ];
                IReadOnlyList<CapturedTrayMenuEntry> level2 =
                [
                    new("Глубокий пункт", true, true, false, static () => { }, null, null)
                ];

                popup.OpenSubMenuForTest("Клавиатура", level1);
                Assert.Equal(1, popup.NavigationDepthForTest);
                Assert.Equal(initialHeight, popup.Height);

                popup.OpenSubMenuForTest("Расписание", level2);
                Assert.Equal(2, popup.NavigationDepthForTest);
                Assert.Equal(initialHeight, popup.Height);

                popup.NavigateBackForTest();
                Assert.Equal(1, popup.NavigationDepthForTest);
                popup.NavigateBackForTest();
                Assert.Equal(0, popup.NavigationDepthForTest);
            }
            catch (Exception ex)
            {
                staException = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(staException);
    }

    [Fact]
    public void CircleToSearchService_ResolveOverlayMonitorBounds_CoversAllMonitorsWithCursorScreenFirst()
    {
        var ext = new System.Drawing.Rectangle(0, 0, 3840, 2160);
        var laptop = new System.Drawing.Rectangle(3840, 0, 3072, 1920);
        var invalid = new System.Drawing.Rectangle(0, 0, 0, 1080);

        // По умолчанию (allMonitors = false) захватывается только монитор под курсором.
        var singleCursor = CircleToSearchService.ResolveOverlayMonitorBounds(
            [ext, invalid, laptop, ext],
            new System.Drawing.Point(4500, 900),
            allMonitors: false);
        Assert.Equal([laptop], singleCursor);

        var singleFallback = CircleToSearchService.ResolveOverlayMonitorBounds(
            [ext, laptop],
            new System.Drawing.Point(-500, -500),
            allMonitors: false);
        Assert.Equal([ext], singleFallback);

        // При allMonitors = true захватываются все мониторы, начиная с экрана под курсором.
        var ordered = CircleToSearchService.ResolveOverlayMonitorBounds(
            [ext, invalid, laptop, ext],
            new System.Drawing.Point(4500, 900),
            allMonitors: true);

        Assert.Equal([laptop, ext], ordered);

        var cursorOutside = CircleToSearchService.ResolveOverlayMonitorBounds(
            [ext, laptop],
            new System.Drawing.Point(-500, -500),
            allMonitors: true);

        Assert.Equal([ext, laptop], cursorOutside);
        Assert.Empty(CircleToSearchService.ResolveOverlayMonitorBounds([invalid], new System.Drawing.Point(0, 0), allMonitors: true));
    }

    [Fact]
    public void GpuController_SelectDisplayRefreshRateTarget_Supports48HzMinimumAndExactBounds()
    {
        Assert.Equal(48, GpuController.SelectDisplayRefreshRateTarget([48, 60, 120], highRefresh: false, currentHz: 120));
        Assert.Equal(120, GpuController.SelectDisplayRefreshRateTarget([48, 60, 120], highRefresh: true, currentHz: 48));
        Assert.Equal(48, GpuController.SelectDisplayRefreshRateTarget([48, 60], highRefresh: false, currentHz: 60));
        Assert.Equal(60, GpuController.SelectDisplayRefreshRateTarget([48, 60], highRefresh: true, currentHz: 48));
        Assert.Equal(60, GpuController.SelectDisplayRefreshRateTarget([60, 165], highRefresh: false, currentHz: 165));
        Assert.Equal(165, GpuController.SelectDisplayRefreshRateTarget([60, 165], highRefresh: true, currentHz: 60));
        Assert.Equal(60, GpuController.SelectDisplayRefreshRateTarget([], highRefresh: false, currentHz: 60));

        var panel4860 = new HardwareProfile(
            "FRI-HXX",
            "FRI-HXX-PCB",
            "AMD Ryzen 7 7840HS",
            CpuVendor.Amd,
            IntegratedGpuVendor.Amd,
            HasDiscreteNvidiaGpu: false,
            IsHonorDevice: true,
            HasHonorWmi: true,
            HasGoodixTouchpad: false,
            HasSpatialAudioApo: false,
            HasMagneticCamera: false,
            MinRefreshHz: 48,
            MaxRefreshHz: 60,
            HonorArchetype.AmdIgpu);
        Assert.True(panel4860.HasMultipleRefreshRates);
        Assert.False(panel4860.HasHighRefreshDisplay);

        var panel60Only = panel4860 with { MinRefreshHz = 60, MaxRefreshHz = 60 };
        Assert.False(panel60Only.HasMultipleRefreshRates);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [Fact]
    public void CaptureReadmeScreenshots_WhenRequested()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("MAGICTRAY_CAPTURE_SCREENSHOTS"), "1", StringComparison.Ordinal))
            return;

        string? rootDir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(rootDir) && !Directory.Exists(Path.Combine(rootDir, "Assets", "Screenshots")))
            rootDir = Path.GetDirectoryName(rootDir);
        Assert.False(string.IsNullOrWhiteSpace(rootDir), "Could not locate Assets\\Screenshots root directory.");

        string screenshotsRoot = Path.Combine(rootDir!, "Assets", "Screenshots");
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            var prevTheme = ThemePalette.Mode;
            var prevStyle = HardwareSettings.ExperimentalAppStylePreset;
            var prevTabPos = HardwareSettings.PopupTabPosition;
            var prevLang = L.OverrideForTests;
            try
            {
                try { System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false); } catch { }
                ThemePalette.Mode = AppThemeMode.Light;
                HardwareSettings.ExperimentalAppStylePreset = AppStylePreset.Classic;
                HardwareSettings.PopupTabPosition = PopupTabPosition.Bottom;

                static void EnsureGdiTextRendering(System.Windows.Forms.Control root)
                {
                    foreach (System.Windows.Forms.Control c in root.Controls)
                    {
                        if (c is System.Windows.Forms.ButtonBase b) b.UseCompatibleTextRendering = false;
                        else if (c is System.Windows.Forms.Label l) l.UseCompatibleTextRendering = false;
                        if (c.HasChildren) EnsureGdiTextRendering(c);
                    }
                }

                static void CaptureForm(System.Windows.Forms.Form form, string outPath)
                {
                    form.StartPosition = System.Windows.Forms.FormStartPosition.Manual;
                    form.Location = new System.Drawing.Point(40, 40);
                    _ = form.Handle;
                    EnsureGdiTextRendering(form);
                    ThemePalette.Apply(form);
                    form.PerformLayout();
                    form.Show();
                    System.Windows.Forms.Application.DoEvents();
                    Thread.Sleep(60);
                    System.Windows.Forms.Application.DoEvents();

                    int w = Math.Max(1, form.Width);
                    int h = Math.Max(1, form.Height);
                    using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    bool printed = false;
                    if (form.FormBorderStyle != System.Windows.Forms.FormBorderStyle.None)
                    {
                        using var g = System.Drawing.Graphics.FromImage(bmp);
                        IntPtr hdc = g.GetHdc();
                        try
                        {
                            printed = PrintWindow(form.Handle, hdc, 2);
                        }
                        finally
                        {
                            g.ReleaseHdc(hdc);
                        }
                    }
                    if (!printed)
                        form.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, w, h));

                    Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
                    bmp.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
                }

                static void CaptureForLang(AppLanguage lang, string targetDir)
                {
                    L.OverrideForTests = lang;

                    using (var deckMain = TrayCommandPopup.CreateForScreenshot(0))
                        CaptureForm(deckMain, Path.Combine(targetDir, "deck_main.png"));

                    using (var deckGpu = TrayCommandPopup.CreateForScreenshot(1))
                        CaptureForm(deckGpu, Path.Combine(targetDir, "deck_gpu.png"));

                    using (var deckHotkeys = TrayCommandPopup.CreateForScreenshot(HotkeysTabForScreenshot()))
                        CaptureForm(deckHotkeys, Path.Combine(targetDir, "deck_hotkeys.png"));

                    using (var trayMenu = StyledTrayMenuPopup.CreateForScreenshot())
                        CaptureForm(trayMenu, Path.Combine(targetDir, "tray_menu.png"));

                    using (var trayCtor = TrayMenuVisibility.BuildDialogForTest())
                        CaptureForm(trayCtor, Path.Combine(targetDir, "tray_constructor.png"));

                    var bios = new DriverComponent(23, "BIOS", "BIOS", "1.15", "DRA-XX", "HONOR MagicBook Pro 16 HUNTER");
                    var igpu = new DriverComponent(3, "Graphics", "Graphics", "32.0.101.9175", string.Empty, "Intel(R) Arc(TM) Graphics");
                    var dgpu = new DriverComponent(301, "NvGraphics", "NVIDIA Graphics", "32.0.16.2140", string.Empty, "NVIDIA GeForce RTX 4060 Laptop GPU");
                    var chip = new DriverComponent(1, "Chipset", "Chipset", "10.1.47.12", string.Empty, "Intel Chipset");
                    var wifi = new DriverComponent(15, "WiFi", "Wi-Fi", "24.90.0.3", string.Empty, "Intel Wi-Fi 6E AX211");
                    var osd = new DriverComponent(38, "OSD", "HONOR OSD", "11.0.4.49", "APP", "HONOR OSD");
                    DriverComponent[] comps = [bios, igpu, dgpu, chip, wifi, osd];
                    DriverUpdate[] updates =
                    [
                        new(bios, "1.16", "1", "https://example.invalid/bios.zip", 1024, null, "2026-12-01", true, IsServiceRelease: true),
                        new(igpu, "32.0.101.9175", "2", "https://example.invalid/igpu.zip", 1024, null, "2026-11-03", false),
                        new(dgpu, "32.0.16.2140", "3", "https://example.invalid/dgpu.zip", 1024, null, "2026-10-18", false),
                        new(chip, "10.1.47.12", "4", "https://example.invalid/chip.zip", 1024, null, "2024-07-09", false),
                        new(wifi, "24.90.0.3", "5", "https://example.invalid/wifi.zip", 1024, null, "2026-08-15", false),
                        new(osd, "11.0.4.69", "6", "https://example.invalid/osd.zip", 1024, null, "2026-04-23", true)
                    ];
                    string hdr = "HONOR MagicBook Pro 16 HUNTER  •  BIOS 1.15";
                    string status = lang == AppLanguage.Russian
                        ? "Каталог HONOR: найдено обновление BIOS 1.16 (Service) • остальные драйверы актуальны"
                        : "HONOR catalog: BIOS 1.16 (Service) update available • all other drivers are up to date";

                    using var drvForm = new DriverManagerForm();
                    drvForm.LoadScreenshotSample(hdr, status, comps, updates);
                    CaptureForm(drvForm, Path.Combine(targetDir, "drivers_bios.png"));
                }

                CaptureForLang(AppLanguage.English, screenshotsRoot);
                CaptureForLang(AppLanguage.Russian, Path.Combine(screenshotsRoot, "ru"));
            }
            catch (Exception ex)
            {
                staException = ex;
            }
            finally
            {
                L.OverrideForTests = prevLang;
                HardwareSettings.PopupTabPosition = prevTabPos;
                HardwareSettings.ExperimentalAppStylePreset = prevStyle;
                ThemePalette.Mode = prevTheme;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(staException);
    }

    private static int HotkeysTabForScreenshot() => TrayCommandPopup.HotkeysTabIndex;

    [Theory]
    [InlineData(0, 3600u)]
    [InlineData(2000, 3000u)]
    [InlineData(3000, 3600u)]
    [InlineData(3800, 4400u)]
    [InlineData(4500, 4400u)]
    public void GpuController_ComputeAdaptiveGamingCapMhz_ScalesFromBaseClock(int baseMhz, uint expectedAcMhz)
    {
        Assert.Equal(expectedAcMhz, GpuController.ComputeAdaptiveGamingCapMhz(baseMhz));
    }

    [Fact]
    public void GpuController_FormatGamingCapGhz_FormatsWithInvariantDecimalDot()
    {
        Assert.Equal("3.6", GpuController.FormatGamingCapGhz(3600));
        Assert.Equal("4.4", GpuController.FormatGamingCapGhz(4400));
        Assert.Equal("3.0", GpuController.FormatGamingCapGhz(3000));
    }

    [Fact]
    public void TrayCommandPopup_DisposedSafetyGuards_DoNotThrow()
    {
        using var popup = TrayCommandPopup.CreateForModalGuardTest();
        _ = popup.Handle;
        popup.Show();
        popup.Close();
        popup.Dispose();

        popup.RequestSafeClose(forceEvenIfPinned: true);
        popup.RestoreFocusForTest();
        TrayCommandPopup.CloseIfUnpinned();
        TrayCommandPopup.CloseIfOpen();
        using var scope = TrayCommandPopup.SuppressAutoCloseScope();
        Assert.True(popup.IsDisposed);
    }

    [Fact]
    public void StyledTrayMenuPopup_QuickHeaderItem_EvaluatesChildrenFactoryLazilyOnce()
    {
        int evalCount = 0;
        var entry = new CapturedTrayMenuEntry("Option", true, false, false, null, null, null);
        var item = new StyledTrayMenuPopup.QuickHeaderItem(
            "profiles",
            "Profiles",
            OnClick: null,
            IsActive: false,
            ChildrenFactory: () =>
            {
                evalCount++;
                return [entry];
            });

        Assert.True(item.HasChildren);
        Assert.Equal(0, evalCount);

        var first = item.ResolveChildren();
        var second = item.ResolveChildren();
        Assert.Equal(1, evalCount);
        Assert.Same(first, second);
        Assert.Single(first!);
    }

    [Fact]
    public void DriverManagerForm_LayoutAndLiteBuildSize_FixDoublingAndOutdatedLabel()
    {
        var origLang = L.OverrideForTests;
        try
        {
            foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.English, AppLanguage.Chinese })
            {
                L.OverrideForTests = lang;
                string lite = DriverManagerForm.FormatBuildSizeLabel(AppBuildFlavor.Lite);
                string standalone = DriverManagerForm.FormatBuildSizeLabel(AppBuildFlavor.Standalone);
                Assert.DoesNotContain("2.3", lite);
                Assert.DoesNotContain("2,3", lite);
                Assert.False(string.IsNullOrWhiteSpace(standalone));
            }
        }
        finally
        {
            L.OverrideForTests = origLang;
        }

        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        string src = File.ReadAllText(Path.Combine(repoRoot, "UI", "DriverManagerForm.cs"));
        Assert.DoesNotContain("~2,3 МБ", src);
        Assert.DoesNotContain("~2.3 MB", src);
        Assert.DoesNotContain("约 2.3 MB", src);
        Assert.DoesNotContain("base.OnLayout(levent);", src);
    }

    [Fact]
    public void TrayCommandPopup_CloseAndRun_ExecutesActionAndClosesPopupEvenAfterDeactivate()
    {
        bool actionRan = false;
        bool popupDisposed = false;
        Exception? staEx = null;

        var t = new Thread(() =>
        {
            try
            {
                using var popup = TrayCommandPopup.CreateForModalGuardTest();
                _ = popup.Handle;
                popup.Show();
                popup.CloseAndRunForTest(() => actionRan = true);

                var sw = System.Diagnostics.Stopwatch.StartNew();
                while ((!actionRan || !popup.IsDisposed) && sw.ElapsedMilliseconds < 500)
                {
                    Application.DoEvents();
                    Thread.Sleep(5);
                }

                popupDisposed = popup.IsDisposed;
            }
            catch (Exception ex)
            {
                staEx = ex;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();

        Assert.Null(staEx);
        Assert.True(actionRan);
        Assert.True(popupDisposed);
    }

    [Fact]
    public void AppProfileService_ResolveEffectiveSettings_MergesBaseProfileOverridesIgpuAndExcludesCoreOcWithClockCap()
    {
        var rtxHw = new HardwareProfile(
            ModelName: "MagicBook Pro 16",
            BoardName: "DRA-XX",
            CpuName: "Intel Core Ultra 7 155H",
            CpuVendor: CpuVendor.Intel,
            IgpuVendor: IntegratedGpuVendor.Intel,
            HasDiscreteNvidiaGpu: true,
            IsHonorDevice: true,
            HasHonorWmi: true,
            HasGoodixTouchpad: false,
            HasSpatialAudioApo: true,
            HasMagneticCamera: false,
            MinRefreshHz: 60,
            MaxRefreshHz: 165,
            Archetype: HonorArchetype.FlagshipNvidiaDgpu,
            DiscreteGpuName: "NVIDIA GeForce RTX 4060 Laptop GPU",
            Vendor: LaptopVendor.Honor);

        var baseSlot = new SystemProfileService.SystemProfile
        {
            SlotIndex = 2,
            Name = "Игровой",
            PowerMode = ProfilePowerMode.Hunter,
            CpuTurboMode = GpuController.CpuTurboMode.GamingCap,
            CpuMaxFreqMhz = 3600,
            CpuEppPercent = 25,
            CpuMaxThrottlePercent = 100,
            IgpuMode = GpuController.IntegratedGpuPowerMode.Balanced,
            RefreshRateHz = -2,
            ColorPreset = ExtendedTools.DisplayColorPreset.DciP3,
            ApplyGpuOc = true,
            GpuCoreOffsetMhz = 105,
            GpuMemOffsetMhz = 300,
            GpuFpsCap = 120
        };

        var app = new AppProfileService.AppProfile
        {
            ExeName = "cs2.exe",
            BaseSystemProfileSlot = 2,
            PowerMode = ProfilePowerMode.Unchanged,
            TurboMode = null,
            IgpuMode = GpuController.IntegratedGpuPowerMode.MaxPerformance,
            RefreshRateHz = 165,
            ShadowBoost = ShadowBoostLevel.Strong,
            GpuClockLimitMhz = 1950,
            GpuMemMhz = 400
        };

        var eff = AppProfileService.ResolveEffectiveSettings(app, baseSlot, rtxHw);
        Assert.Equal(ProfilePowerMode.Hunter, eff.PowerMode);
        Assert.Equal(GpuController.CpuTurboMode.GamingCap, eff.TurboMode);
        Assert.Equal(3600, eff.CpuMaxFreqMhz);
        Assert.Equal(GpuController.IntegratedGpuPowerMode.MaxPerformance, eff.IgpuMode);
        Assert.Equal(165, eff.RefreshRateHz);
        Assert.Equal(ExtendedTools.DisplayColorPreset.DciP3, eff.ColorPreset);
        Assert.Equal(ShadowBoostLevel.Strong, eff.ShadowBoost);
        Assert.Equal(1950, eff.GpuClockLimitMhz);
        Assert.Equal(0, eff.GpuCoreMhz);
        Assert.Equal(400, eff.GpuMemMhz);
        Assert.Equal(120, eff.GpuFpsCap);

        // На ноутбуке без dGPU и с одним 60 Гц режимом неподдерживаемые опции отсеиваются.
        var genericIgpuHw = rtxHw with
        {
            HasDiscreteNvidiaGpu = false,
            HasHonorWmi = false,
            MinRefreshHz = 60,
            MaxRefreshHz = 60,
            IgpuVendor = IntegratedGpuVendor.Amd
        };
        var effGeneric = AppProfileService.ResolveEffectiveSettings(app, baseSlot, genericIgpuHw);
        Assert.Equal(ProfilePowerMode.Unchanged, effGeneric.PowerMode);
        Assert.Equal(0, effGeneric.RefreshRateHz);
        Assert.Equal(0, effGeneric.GpuClockLimitMhz);
        Assert.Null(effGeneric.GpuCoreMhz);
        Assert.Null(effGeneric.GpuMemMhz);
        Assert.Null(effGeneric.GpuFpsCap);
    }

    [Fact]
    public void AppProfileService_EditorDialog_HidesUnsupportedHardwareControls()
    {
        Exception? staEx = null;
        var t = new Thread(() =>
        {
            try
            {
                var singleHzGenericAmd = new HardwareProfile(
                    ModelName: "Laptop AMD",
                    BoardName: "GENERIC-AMD",
                    CpuName: "AMD Ryzen 7 7840HS",
                    CpuVendor: CpuVendor.Amd,
                    IgpuVendor: IntegratedGpuVendor.Amd,
                    HasDiscreteNvidiaGpu: false,
                    IsHonorDevice: false,
                    HasHonorWmi: false,
                    HasGoodixTouchpad: false,
                    HasSpatialAudioApo: false,
                    HasMagneticCamera: false,
                    MinRefreshHz: 60,
                    MaxRefreshHz: 60,
                    Archetype: HonorArchetype.GenericWindowsLaptop,
                    Vendor: LaptopVendor.Generic);

                using var dlg = AppProfileService.BuildProfileEditorFormForHardwareTest(singleHzGenericAmd);
                Assert.NotNull(dlg.Controls.Find("cmbBaseProfile", true).SingleOrDefault());
                Assert.NotNull(dlg.Controls.Find("cmbTurbo", true).SingleOrDefault());
                Assert.NotNull(dlg.Controls.Find("cmbIgpu", true).SingleOrDefault());
                Assert.NotNull(dlg.Controls.Find("cmbShadow", true).SingleOrDefault());
                Assert.Empty(dlg.Controls.Find("cmbPowerMode", true));
                Assert.Empty(dlg.Controls.Find("cmbRefresh", true));
                Assert.Empty(dlg.Controls.Find("cmbColor", true));
                Assert.Empty(dlg.Controls.Find("cbGpuOc", true));
                Assert.Empty(dlg.Controls.Find("ocPanel", true));
            }
            catch (Exception ex)
            {
                staEx = ex;
            }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(staEx);
    }

    [Fact]
    public void SystemProfileService_DefersUnattendedAutoTriggerWhileAppProfileActive()
    {
        using var svc = new SystemProfileService(_ => { }, () => { });
        svc.UseMemoryDefaultsForScreenshot(HardwareCapabilities.Current);
        bool overrideActive = true;
        svc.IsAppProfileOverrideActive = () => overrideActive;

        svc.ApplyProfileSlot(3, "AC connected", isUnattendedAutoTrigger: true);
        Assert.Equal(3, svc.DeferredAutoTriggerSlotForTest);
        Assert.Equal(3, svc.ConsumeDeferredAutoTriggerSlot());
        Assert.Equal(-1, svc.DeferredAutoTriggerSlotForTest);
    }

    [Fact]
    public void ClipboardHistoryService_InputStructSize_Is40BytesOnX64()
    {
        if (IntPtr.Size == 8)
            Assert.Equal(40, ClipboardHistoryService.GetInputStructSize());
    }

    [Fact]
    public void GpuOverclockController_BuildClockLimitPresetsMhz_AdaptsToMeasuredMaxClock()
    {
        Assert.Equal(GpuOverclockController.ClockLimitPresetsMhz, GpuOverclockController.BuildClockLimitPresetsMhz(0));
        Assert.Equal(GpuOverclockController.ClockLimitPresetsMhz, GpuOverclockController.BuildClockLimitPresetsMhz(4500));

        int[] low2100 = GpuOverclockController.BuildClockLimitPresetsMhz(2100);
        Assert.Equal(0, low2100[0]);
        Assert.Equal(2100, low2100[^1]);
        Assert.Contains(1950, low2100);
        Assert.DoesNotContain(2400, low2100);

        int[] mid2580 = GpuOverclockController.BuildClockLimitPresetsMhz(2580);
        Assert.Contains(2550, mid2580);
        Assert.DoesNotContain(2580, mid2580); // diff < 45

        int[] high3000 = GpuOverclockController.BuildClockLimitPresetsMhz(3000);
        Assert.Equal(3000, high3000[^1]);
        Assert.Contains(2250, high3000);
    }

    [Fact]
    public void GpuController_BuildCombinedMagnificationMatrix_CombinesEyeCareAndShadowBoost()
    {
        float[] id = GpuController.BuildCombinedMagnificationMatrix(0, 0);
        Assert.Equal(25, id.Length);
        Assert.Equal(1f, id[0], 4);
        Assert.Equal(1f, id[6], 4);
        Assert.Equal(1f, id[12], 4);
        Assert.Equal(0f, id[20], 4);

        float[] warm = GpuController.BuildCombinedMagnificationMatrix(1, 0);
        Assert.True(warm[12] < 1f && warm[12] > 0.5f);

        float[] shadow = GpuController.BuildCombinedMagnificationMatrix(0, 1);
        Assert.Equal(0.08f, shadow[20], 4);
        Assert.Equal(0.90f, shadow[0], 4);

        float[] combined = GpuController.BuildCombinedMagnificationMatrix(1, 1);
        Assert.All(combined, v => Assert.False(float.IsNaN(v) || float.IsInfinity(v)));
        Assert.True(combined[12] < combined[0]);
        Assert.True(combined[20] > 0f);
    }

    [Fact]
    public void InternalDisplayController_DecideAction_DoesNotKeepStaleExternalOnlyWhenBuiltInActive()
    {
        // Встроенная матрица активна при 2 экранах, даже если cachedExternalOnly устарел ->
        // переходим на ExternalOnly, а не залипаем в RestoreExtend.
        Assert.Equal(
            InternalDisplayController.DisplayToggleAction.SwitchToExternalOnly,
            InternalDisplayController.DecideAction(
                hasAnyBuiltInPanel: true,
                builtInPanelActive: true,
                activeScreenCount: 2,
                cachedExternalOnly: true));

        // Когда встроенная матрица уже отключена — всегда возвращаем Extend.
        Assert.Equal(
            InternalDisplayController.DisplayToggleAction.RestoreExtend,
            InternalDisplayController.DecideAction(
                hasAnyBuiltInPanel: true,
                builtInPanelActive: false,
                activeScreenCount: 1,
                cachedExternalOnly: false));
    }

    [Fact]
    public void SystemProfileService_HasActiveTriggerWithContext_RespectsConditions()
    {
        using var svc = new SystemProfileService(_ => { }, () => { });
        var hw = HardwareCapabilities.Classify(HardwareCapabilities.KnownModelArchetypes[0].Probe);
        svc.UseMemoryDefaultsForScreenshot(hw);
        Assert.False(svc.HasActiveTrigger(ProfileTrigger.OnBattery, onAc: false, screenCount: 1));

        var presets = SystemProfileService.CreateHardwareDefaults(hw);
        presets[0].Triggers = ProfileTrigger.OnBattery;
        presets[0].Conditions = ProfileCondition.RequireBattery;
        presets[3].Triggers = ProfileTrigger.OnAcConnected;
        presets[3].Conditions = ProfileCondition.RequireAc | ProfileCondition.RequireExternalMonitor;

        Assert.NotNull(SystemProfileService.FindTriggeredProfile(presets, ProfileTrigger.OnBattery, onAc: false, screenCount: 1));
        Assert.Null(SystemProfileService.FindTriggeredProfile(presets, ProfileTrigger.OnBattery, onAc: true, screenCount: 1));

        Assert.Null(SystemProfileService.FindTriggeredProfile(presets, ProfileTrigger.OnAcConnected, onAc: true, screenCount: 1));
        Assert.NotNull(SystemProfileService.FindTriggeredProfile(presets, ProfileTrigger.OnAcConnected, onAc: true, screenCount: 2));
    }

    [Fact]
    public void AudioOutputSwitchService_SelectNextEndpoint_CyclesDeterministicallyAndFormatsOsd()
    {
        Assert.Equal(AudioEndpointKind.Bluetooth, AudioOutputSwitchService.InferEndpointKind("Sony WH-1000XM5 (Bluetooth)"));
        Assert.Equal(AudioEndpointKind.Headphones, AudioOutputSwitchService.InferEndpointKind("Наушники (HyperX Cloud II)"));
        Assert.Equal(AudioEndpointKind.Monitor, AudioOutputSwitchService.InferEndpointKind("LG UltraGear (NVIDIA High Definition Audio)"));
        Assert.Equal(AudioEndpointKind.Speakers, AudioOutputSwitchService.InferEndpointKind("Динамики (Realtek Audio)"));

        var endpoints = new AudioOutputEndpoint[]
        {
            new("id-3", "Speakers (Realtek)", AudioEndpointKind.Speakers),
            new("id-1", "AirPods Pro (Bluetooth)", AudioEndpointKind.Bluetooth),
            new("id-2", "HyperX Headphones", AudioEndpointKind.Headphones)
        };

        var (sorted, firstNext) = AudioOutputSwitchService.SelectNextEndpoint(endpoints, "id-1");
        Assert.Equal(["id-1", "id-2", "id-3"], sorted.Select(e => e.Id).ToArray());
        Assert.Equal(1, firstNext);

        var (_, wrapIdx) = AudioOutputSwitchService.SelectNextEndpoint(endpoints, "id-3");
        Assert.Equal(0, wrapIdx);

        var (_, unknownIdx) = AudioOutputSwitchService.SelectNextEndpoint(endpoints, "missing-id");
        Assert.Equal(0, unknownIdx);

        string osd = AudioOutputSwitchService.FormatOsdList(sorted, 1);
        Assert.Contains("   AirPods Pro (Bluetooth)", osd);
        Assert.Contains("▸ HyperX Headphones", osd);
        Assert.Contains("   Speakers (Realtek)", osd);

        var many = Enumerable.Range(1, 7)
            .Select(i => new AudioOutputEndpoint($"id-{i}", $"Device {i:D2}", AudioEndpointKind.Speakers))
            .ToArray();
        string windowed = AudioOutputSwitchService.FormatOsdList(many, 5, maxVisible: 5);
        Assert.Equal(5, windowed.Split(Environment.NewLine).Length);
        Assert.Contains("▸ Device 06", windowed);
    }

    [Fact]
    public void CustomHotkeyManager_IncludesAudioAndMediaActions_AndMediaInputIs40BytesOnX64()
    {
        var actions = CustomHotkeyManager.GetHotkeyPickerActions();
        Assert.Contains(actions, a => a.Id == "audio_output_cycle");
        Assert.Contains(actions, a => a.Id == "media_play_pause");
        Assert.Contains(actions, a => a.Id == "media_next_track");
        Assert.Contains(actions, a => a.Id == "media_prev_track");

        Assert.Equal("←", CustomHotkeyManager.FormatKeyName(Keys.Left));
        Assert.Equal("→", CustomHotkeyManager.FormatKeyName(Keys.Right));
        Assert.Equal("↑", CustomHotkeyManager.FormatKeyName(Keys.Up));
        Assert.Equal("↓", CustomHotkeyManager.FormatKeyName(Keys.Down));

        if (IntPtr.Size == 8)
            Assert.Equal(40, CustomHotkeyManager.GetMediaInputStructSize());
    }

    [Fact]
    public void ShellTrayIcon_NotifyIconDataSize_IsValidV4Struct()
    {
        int size = ShellTrayIcon.GetNotifyIconDataSize();
        if (IntPtr.Size == 8)
            Assert.Equal(976, size);
        else
            Assert.True(size >= 900);
    }

    [Fact]
    public void ToastPopup_PaintToastIcon_RendersAudioAndMediaGlyphsWithoutThrowing()
    {
        var kinds = new[]
        {
            ToastIconKind.AudioSpeakers,
            ToastIconKind.AudioHeadphones,
            ToastIconKind.MediaPlayPause,
            ToastIconKind.MediaNext,
            ToastIconKind.MediaPrev
        };

        using var bmp = new Bitmap(64, 64);
        using var g = Graphics.FromImage(bmp);
        var rect = new Rectangle(8, 8, 48, 48);
        foreach (var kind in kinds)
        {
            g.Clear(Color.FromArgb(30, 32, 38));
            ToastPopup.PaintToastIcon(g, rect, kind, Color.DeepSkyBlue, isDark: true);
        }

        using var profilesBmp = new Bitmap(32, 32);
        using var ctorBmp = new Bitmap(32, 32);
        using (var gp = Graphics.FromImage(profilesBmp))
            TrayIconFactory.DrawQuickActionGlyph(gp, new RectangleF(4, 4, 24, 24), "profiles", Color.White, Color.DeepSkyBlue, false);
        using (var gc = Graphics.FromImage(ctorBmp))
            TrayIconFactory.DrawFooterActionGlyph(gc, new RectangleF(4, 4, 24, 24), "tray_constructor", Color.White, Color.DeepSkyBlue, false);

        bool differs = false;
        for (int y = 0; y < 32 && !differs; y++)
        {
            for (int x = 0; x < 32; x++)
            {
                if (profilesBmp.GetPixel(x, y).ToArgb() != ctorBmp.GetPixel(x, y).ToArgb())
                {
                    differs = true;
                    break;
                }
            }
        }
        Assert.True(differs, "tray_constructor glyph must be visually distinct from profiles glyph");
    }

    [Fact]
    public void DiagnosticsService_SelectEnergyMeterCounters_MatchesIntelAndAmdIgpuRails()
    {
        var intel = DiagnosticsService.SelectEnergyMeterCounters(
        [
            @"\Energy Meter(RAPL_Package0_PKG)\Power",
            @"\Energy Meter(RAPL_Package0_PP1)\Power"
        ]);
        Assert.Equal(@"\Energy Meter(RAPL_Package0_PKG)\Power", intel.PkgCounterPath);
        Assert.Equal(@"\Energy Meter(RAPL_Package0_PP1)\Power", intel.IgpuCounterPath);

        var amd = DiagnosticsService.SelectEnergyMeterCounters(
        [
            @"\Energy Meter(RAPL_Package0_PKG)\Power",
            @"\Energy Meter(AMD_APU_GFX)\Power",
            @"\Energy Meter(NVIDIA_RTX_GPU)\Power"
        ]);
        Assert.Equal(@"\Energy Meter(RAPL_Package0_PKG)\Power", amd.PkgCounterPath);
        Assert.Equal(@"\Energy Meter(AMD_APU_GFX)\Power", amd.IgpuCounterPath);
    }

    [Fact]
    public void TrayHoverCardPopup_UnifiedMetricOrder_PutsTempFirstAndIncludesCpuLoad()
    {
        Exception? staEx = null;
        var t = new Thread(() =>
        {
            try
            {
                using var popup = TrayHoverCardPopup.CreateForLayoutTest();
                popup.ApplySnapshot(new TrayTelemetrySnapshot(
                    BiosModeShort: "Умный",
                    BiosModeFull: "Умный",
                    ActiveProfileShort: "Тихий",
                    ActiveProfileFull: "Тихий",
                    CpuTempC: 54,
                    CpuWatts: 18.2,
                    HasDiscreteGpu: false,
                    DgpuState: GpuController.DgpuPowerState.NotPresent,
                    DgpuTempC: null,
                    DgpuWatts: null,
                    IgpuLabel: "AMD Radeon",
                    IgpuWatts: 3.4,
                    BatteryProtectionText: "70–90%",
                    BatteryWatts: -9.5,
                    BatteryTempC: 31,
                    SystemWatts: 9.5,
                    SystemPowerKind: SystemPowerKind.BatteryTotal,
                    Fan1Rpm: 1600,
                    Fan2Rpm: 1400,
                    Fan1TargetRpm: null,
                    Fan2TargetRpm: null,
                    IgpuTempC: 48,
                    IgpuLoadPercent: 12,
                    CpuLoadPercent: 25));

                static IEnumerable<Label> AllLabels(Control root)
                {
                    foreach (Control c in root.Controls)
                    {
                        if (c is Label lbl) yield return lbl;
                        foreach (var sub in AllLabels(c)) yield return sub;
                    }
                }

                var texts = AllLabels(popup).Select(l => l.Text).ToArray();
                Assert.Contains(texts, s => s.Contains("54°C") && s.Contains("25%") && s.IndexOf("54°C", StringComparison.Ordinal) < s.IndexOf("25%", StringComparison.Ordinal));
                Assert.Contains(texts, s => s.Contains("48°C") && s.Contains("12%") && s.Contains("3.4") || s.Contains("3,4"));
                Assert.Contains(texts, s => s.StartsWith("31°C", StringComparison.Ordinal) && s.EndsWith("70–90%", StringComparison.Ordinal));
            }
            catch (Exception ex) { staEx = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(staEx);
    }

    [Fact]
    public void ToastPopup_EmphasizeMarkedLine_RendersLargerActiveLineWithoutClipping()
    {
        foreach (var pal in new[] { ThemePalette.LightPaletteForTests, ThemePalette.DarkPaletteForTests })
        {
            using var normal = ToastPopup.CreateForLayoutTest(
                "Аудиовыход (2/3)",
                "   Speakers\n▸ AirPods Pro\n   Monitor HDMI",
                icon: ToastIconKind.AudioHeadphones,
                paletteOverride: pal,
                emphasizeMarkedLine: false);
            using var featured = ToastPopup.CreateForLayoutTest(
                "Аудиовыход (2/3)",
                "   Speakers\n▸ AirPods Pro\n   Monitor HDMI",
                icon: ToastIconKind.AudioHeadphones,
                paletteOverride: pal,
                emphasizeMarkedLine: true);

            using var bmpNormal = normal.RenderToBitmapForTest();
            using var bmpFeatured = featured.RenderToBitmapForTest();
            Assert.True(bmpFeatured.Height > bmpNormal.Height, $"[Dark={pal.IsDark}] Expected taller OSD when active line is emphasized ({bmpFeatured.Height} vs {bmpNormal.Height})");
        }
    }

    [Fact]
    public void ClipboardHistoryService_IsHotkeyConflicted_FalseWhenFeatureDisabled()
    {
        bool prevEnabled = HardwareSettings.ClipboardHistoryEnabled;
        uint prevMod = HardwareSettings.ClipboardHotkeyModifiers;
        uint prevKey = HardwareSettings.ClipboardHotkeyKey;
        try
        {
            HardwareSettings.ClipboardHistoryEnabled = false;
            HardwareSettings.ClipboardHotkeyModifiers = 0x0003;
            HardwareSettings.ClipboardHotkeyKey = 0x56;
            using var svc = new ClipboardHistoryService(IntPtr.Zero);
            Assert.False(svc.IsHotkeyConflicted);
        }
        finally
        {
            HardwareSettings.ClipboardHistoryEnabled = prevEnabled;
            HardwareSettings.ClipboardHotkeyModifiers = prevMod;
            HardwareSettings.ClipboardHotkeyKey = prevKey;
        }
    }

    [Fact]
    public void TrayCommandPopup_AllDeckCards_HaveUniformWidthAndRenderCleanly()
    {
        Exception? staEx = null;
        var t = new Thread(() =>
        {
            try
            {
                static IEnumerable<Control> Flatten(Control root)
                {
                    foreach (Control c in root.Controls)
                    {
                        yield return c;
                        foreach (var sub in Flatten(c))
                            yield return sub;
                    }
                }

                void AssertTabCards(int tabIndex, int minExpectedCards)
                {
                    using var deck = TrayCommandPopup.CreateForScreenshot(tabIndex);
                    _ = deck.Handle;
                    deck.PerformLayout();

                    var cards = Flatten(deck)
                        .Where(c => string.Equals(c.Tag as string, "deck-card", StringComparison.Ordinal))
                        .ToList();
                    Assert.True(cards.Count >= minExpectedCards, $"Tab {tabIndex}: expected at least {minExpectedCards} deck card(s), got {cards.Count}");

                    int expectedW = cards[0].Width;
                    Assert.True(expectedW >= 300);
                    foreach (var card in cards)
                    {
                        Assert.Equal(expectedW, card.Width);
                        Assert.True(card.Right <= card.Parent!.ClientSize.Width,
                            $"Tab {tabIndex} card right {card.Right} exceeds stack width {card.Parent!.ClientSize.Width}");
                        var cardIssues = ThemePalette.InspectLayoutOverflow(card);
                        Assert.True(
                            cardIssues.Count == 0,
                            $"Tab {tabIndex} deck card layout overflow:\n" + string.Join("\n", cardIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }

                    using var bmp = new Bitmap(Math.Max(1, cards[0].Width), Math.Max(1, cards[0].Height));
                    cards[0].DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                }

                // Вкладка «Обзор» на headless VM без HONOR WMI/батареи может содержать 1 карточку,
                // а вкладка «Хоткеи» гарантированно содержит 2+ карточки на любой машине.
                AssertTabCards(0, minExpectedCards: 1);
                AssertTabCards(4, minExpectedCards: 2);
            }
            catch (Exception ex) { staEx = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(staEx);
    }

    [Fact]
    public void PreRelease_AllControlDeckTabsAndDialogBuilders_OpenCleanlyAndPaintFast()
    {
        Exception? staEx = null;
        long warmDeckMs = -1;
        var t = new Thread(() =>
        {
            try
            {
                // Прогрев + точный замер времени создания и отрисовки Пульта с 6 вкладками.
                using (var warmup = TrayCommandPopup.CreateForScreenshot(0))
                {
                    _ = warmup.Handle;
                    warmup.PerformLayout();
                }

                var sw = Stopwatch.StartNew();
                using (var measured = TrayCommandPopup.CreateForScreenshot(0))
                {
                    _ = measured.Handle;
                    measured.PerformLayout();
                    using var bmp = new Bitmap(Math.Max(1, measured.Width), Math.Max(1, measured.Height));
                    measured.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                }
                sw.Stop();
                warmDeckMs = sw.ElapsedMilliseconds;
                Assert.True(warmDeckMs < 2500, $"Control Deck build + paint took too long: {warmDeckMs} ms");

                for (int tab = 0; tab < 6; tab++)
                {
                    using var tabPopup = TrayCommandPopup.CreateForScreenshot(tab);
                    _ = tabPopup.Handle;
                    tabPopup.PerformLayout();
                }

                using var profSvc = new SystemProfileService(_ => { }, () => { });
                profSvc.SetAppProfileOpener(() => { });
                using var apSvc = new AppProfileService(_ => { }, () => { }, profSvc);
                using var profDlg = profSvc.BuildManagerFormForTest(HardwareCapabilities.Current);
                using var apMgr = apSvc.BuildManagerFormForTest();
                using var apEdit = AppProfileService.BuildProfileEditorFormForTest();
                using var hkDlg = CustomHotkeyManager.BuildHotkeysDialogForTest();
                using var drvDlg = new DriverManagerForm();
                using var appDlg = AppearanceSettingsDialog.BuildDialogForTest();
                using var helpDlg = ExtendedTools.BuildInfoAndHelpFormForTest();
                using var kbDlg = HubDialogs.BuildKeyboardHubFormForTest();
                using var miniDlg = LiveTelemetryMiniMonitorForm.BuildSettingsDialogForTest();
                using var hygDlg = SystemHygieneService.BuildDialogForTest();
                using var healthDlg = HardwareHealthCheckService.BuildDialogForTest();
                using var backupDlg = SettingsBackupService.BuildUnifiedBackupFormForTest();
                using var extOcDlg = ExperimentalFeaturesForm.BuildExtendedOcConfirmFormForTest();
                using var fnTrigDlg = ExperimentalFnTriggers.BuildEditorFormForTest();

                foreach (Form dlg in new Form[]
                {
                    profDlg, apMgr, apEdit, hkDlg, drvDlg, appDlg, helpDlg,
                    kbDlg, miniDlg, hygDlg, healthDlg, backupDlg, extOcDlg, fnTrigDlg
                })
                {
                    _ = dlg.Handle;
                    dlg.PerformLayout();
                    Assert.True(dlg.Width > 100 && dlg.Height > 80, $"Dialog {dlg.Text} collapsed");
                }
            }
            catch (Exception ex) { staEx = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(staEx);
    }

    [Fact]
    public void PreRelease_ProfilesAppProfilesAndAutoPower_CoordinateWithoutConflict()
    {
        var hw = HardwareCapabilities.Classify(HardwareCapabilities.KnownModelArchetypes[0].Probe);
        using var profSvc = new SystemProfileService(_ => { }, () => { });
        var presets = SystemProfileService.CreateHardwareDefaults(hw);
        Assert.All(presets, p => Assert.Equal(ProfileTrigger.None, p.Triggers));

        presets[0].Triggers = ProfileTrigger.OnBattery;
        presets[0].Conditions = ProfileCondition.RequireBattery;
        presets[3].Triggers = ProfileTrigger.OnAcConnected;
        presets[3].Conditions = ProfileCondition.RequireAc | ProfileCondition.RequireExternalMonitor;

        // Условия корректно фильтруют ложные срабатывания при смене питания / монитора.
        Assert.Null(SystemProfileService.FindTriggeredProfile(presets, ProfileTrigger.OnAcConnected, onAc: true, screenCount: 1));
        Assert.NotNull(SystemProfileService.FindTriggeredProfile(presets, ProfileTrigger.OnAcConnected, onAc: true, screenCount: 2));

        // Пока активен игровой автопрофиль, фоновые триггеры откладываются и применяются при выходе.
        profSvc.UseMemoryDefaultsForScreenshot(hw);
        bool gameActive = true;
        profSvc.IsAppProfileOverrideActive = () => gameActive;
        profSvc.ApplyProfileSlot(0, "Battery", isUnattendedAutoTrigger: true);
        Assert.Equal(0, profSvc.DeferredAutoTriggerSlotForTest);
        gameActive = false;
        Assert.Equal(0, profSvc.ConsumeDeferredAutoTriggerSlot());
        Assert.Equal(-1, profSvc.DeferredAutoTriggerSlotForTest);

        // Автовозврат при подключении сети уважает ручное отключение dGPU.
        var manualOffPlan = MagicTrayContext.BuildAutoAcRestorePlan(
            autoDisabledDgpuOnBattery: true,
            hasDiscreteGpu: true,
            isDgpuCurrentlyEnabled: false,
            previousRefreshHz: 165,
            currentRefreshHz: 60,
            manualDgpuDisabled: true);
        Assert.False(manualOffPlan.ShouldEnableDgpu);
        Assert.Equal(165, manualOffPlan.TargetRefreshHz);

        var autoRestorePlan = MagicTrayContext.BuildAutoAcRestorePlan(
            autoDisabledDgpuOnBattery: true,
            hasDiscreteGpu: true,
            isDgpuCurrentlyEnabled: false,
            previousRefreshHz: 165,
            currentRefreshHz: 60,
            previousIgpuMode: GpuController.IntegratedGpuPowerMode.Balanced,
            currentIgpuMode: GpuController.IntegratedGpuPowerMode.MaxBattery,
            manualDgpuDisabled: false);
        Assert.True(autoRestorePlan.ShouldEnableDgpu);
        Assert.Equal(165, autoRestorePlan.TargetRefreshHz);
        Assert.Equal(GpuController.IntegratedGpuPowerMode.Balanced, autoRestorePlan.TargetIgpuMode);
    }

    [Fact]
    public void CustomHotkeyManager_TryGetReservedShortcutReason_DetectsCtrlVAndStandardShortcuts()
    {
        const uint ctrl = 0x0002;
        const uint alt = 0x0001;
        const uint shift = 0x0004;

        Assert.True(CustomHotkeyManager.TryGetReservedShortcutReason(ctrl, (uint)Keys.V, out string? vReason));
        Assert.False(string.IsNullOrWhiteSpace(vReason));
        Assert.True(CustomHotkeyManager.TryGetReservedShortcutReason(ctrl, (uint)Keys.C, out _));
        Assert.True(CustomHotkeyManager.TryGetReservedShortcutReason(ctrl, (uint)Keys.X, out _));
        Assert.True(CustomHotkeyManager.TryGetReservedShortcutReason(ctrl, (uint)Keys.Z, out _));
        Assert.True(CustomHotkeyManager.TryGetReservedShortcutReason(ctrl, (uint)Keys.A, out _));
        Assert.True(CustomHotkeyManager.TryGetReservedShortcutReason(ctrl, (uint)Keys.S, out _));
        Assert.True(CustomHotkeyManager.TryGetReservedShortcutReason(alt, (uint)Keys.F4, out _));
        Assert.True(CustomHotkeyManager.TryGetReservedShortcutReason(alt, (uint)Keys.Tab, out _));
        Assert.True(CustomHotkeyManager.TryGetReservedShortcutReason(shift, (uint)Keys.A, out _));

        Assert.False(CustomHotkeyManager.TryGetReservedShortcutReason(ctrl | alt, (uint)Keys.V, out _));
        Assert.False(CustomHotkeyManager.TryGetReservedShortcutReason(ctrl | shift, (uint)Keys.M, out _));
        Assert.False(CustomHotkeyManager.TryGetReservedShortcutReason(ctrl | alt | shift, (uint)Keys.V, out _));
    }

    [Fact]
    public void CustomHotkeyManager_ValidateCandidateHotkey_DetectsInternalAndExternalConflicts()
    {
        const uint ctrl = 0x0002;
        const uint alt = 0x0001;

        uint prevMod = HardwareSettings.CircleSearchHotkeyModifiers;
        uint prevKey = HardwareSettings.CircleSearchHotkeyKey;
        try
        {
            HardwareSettings.CircleSearchHotkeyModifiers = ctrl | alt;
            HardwareSettings.CircleSearchHotkeyKey = (uint)Keys.K;

            var reserved = CustomHotkeyManager.ValidateCandidateHotkey(ctrl, (uint)Keys.V, "clipboard", (_, _) => true);
            Assert.Equal(CustomHotkeyManager.HotkeyConflictKind.ReservedSystemOrEditor, reserved.Kind);

            var internalDup = CustomHotkeyManager.ValidateCandidateHotkey(ctrl | alt, (uint)Keys.K, "clipboard", (_, _) => true);
            Assert.Equal(CustomHotkeyManager.HotkeyConflictKind.UsedByMagicTray, internalDup.Kind);

            var sameOwnerOk = CustomHotkeyManager.ValidateCandidateHotkey(ctrl | alt, (uint)Keys.K, "circle", (_, _) => true);
            Assert.Equal(CustomHotkeyManager.HotkeyConflictKind.None, sameOwnerOk.Kind);

            var externalBusy = CustomHotkeyManager.ValidateCandidateHotkey(ctrl | alt, (uint)Keys.J, "clipboard", (_, _) => false);
            Assert.Equal(CustomHotkeyManager.HotkeyConflictKind.OccupiedByOtherApp, externalBusy.Kind);
        }
        finally
        {
            HardwareSettings.CircleSearchHotkeyModifiers = prevMod;
            HardwareSettings.CircleSearchHotkeyKey = prevKey;
        }
    }

    [Fact]
    public void ClipboardAndCircleFallbacks_DoNotUseBareAltShift()
    {
        const uint modAlt = 0x0001;
        const uint modControl = 0x0002;
        const uint modShift = 0x0004;

        Assert.All(ClipboardHistoryService.DefaultFallbackCombos, c =>
            Assert.False((c.Mods & 0x000Fu) == (modAlt | modShift) && (c.Mods & modControl) == 0));

        Assert.All(CircleToSearchService.DefaultFallbackCombos, c =>
            Assert.False((c.Mods & 0x000Fu) == (modAlt | modShift) && (c.Mods & modControl) == 0));
    }

    [Fact]
    public void ClipboardHistoryService_IsHotkeyConflicted_TrueForReservedCtrlVEvenWhenFeatureDisabled()
    {
        bool prevEnabled = HardwareSettings.ClipboardHistoryEnabled;
        uint prevMod = HardwareSettings.ClipboardHotkeyModifiers;
        uint prevKey = HardwareSettings.ClipboardHotkeyKey;
        try
        {
            HardwareSettings.ClipboardHistoryEnabled = false;
            HardwareSettings.ClipboardHotkeyModifiers = 0x0002; // Ctrl + V
            HardwareSettings.ClipboardHotkeyKey = (uint)Keys.V;

            using var svc = new ClipboardHistoryService(IntPtr.Zero);
            var conflict = svc.GetCurrentHotkeyConflict();
            Assert.Equal(CustomHotkeyManager.HotkeyConflictKind.ReservedSystemOrEditor, conflict.Kind);
            Assert.True(svc.IsHotkeyConflicted);
        }
        finally
        {
            HardwareSettings.ClipboardHistoryEnabled = prevEnabled;
            HardwareSettings.ClipboardHotkeyModifiers = prevMod;
            HardwareSettings.ClipboardHotkeyKey = prevKey;
        }
    }

    [Fact]
    public void CustomHotkeyManager_SuspendAllHotkeysForCapture_InvokesFactoryAndScreenshotConflictDetected()
    {
        var prevFactory = CustomHotkeyManager.SuspendAllHotkeysForCaptureFactory;
        uint prevShotMod = GpuController.ScreenshotHotkeyModifiers;
        uint prevShotKey = GpuController.ScreenshotHotkeyKey;
        try
        {
            bool suspended = false;
            bool resumed = false;
            CustomHotkeyManager.SuspendAllHotkeysForCaptureFactory = () =>
            {
                suspended = true;
                return new ActionDisposable(() => resumed = true);
            };

            using (CustomHotkeyManager.SuspendAllHotkeysForCapture())
            {
                Assert.True(suspended);
                Assert.False(resumed);
            }
            Assert.True(resumed);

            // Проверка пересечения со слотом скриншота.
            GpuController.SetCustomScreenshotHotkey(0x0003u, (uint)Keys.P);
            var hit = CustomHotkeyManager.ValidateCandidateHotkey(0x0003u, (uint)Keys.P, "clipboard", (_, _) => true);
            Assert.Equal(CustomHotkeyManager.HotkeyConflictKind.UsedByMagicTray, hit.Kind);

            var sameSlot = CustomHotkeyManager.ValidateCandidateHotkey(0x0003u, (uint)Keys.P, "screenshot", (_, _) => true);
            Assert.Equal(CustomHotkeyManager.HotkeyConflictKind.None, sameSlot.Kind);
        }
        finally
        {
            CustomHotkeyManager.SuspendAllHotkeysForCaptureFactory = prevFactory;
            GpuController.SetCustomScreenshotHotkey(prevShotMod, prevShotKey);
        }
    }

    private sealed class ActionDisposable(Action onDispose) : IDisposable
    {
        private Action? _onDispose = onDispose;
        public void Dispose() => Interlocked.Exchange(ref _onDispose, null)?.Invoke();
    }

    [Fact]
    public void ExtendedTools_ResolveDonationQrInfo_SwitchesByLanguageAndEmbeddedResourcesExist()
    {
        var ru = ExtendedTools.ResolveDonationQrInfo(AppLanguage.Russian);
        Assert.Equal("cloudtips_qr.png", ru.ResourceFileName);
        Assert.Contains("cloudtips.ru", ru.Url);

        var en = ExtendedTools.ResolveDonationQrInfo(AppLanguage.English);
        Assert.Equal("tribute_web_qr.png", en.ResourceFileName);
        Assert.Equal("https://web.tribute.tg/d/ViY", en.Url);

        var zh = ExtendedTools.ResolveDonationQrInfo(AppLanguage.Chinese);
        Assert.Equal("tribute_web_qr.png", zh.ResourceFileName);
        Assert.Equal("https://web.tribute.tg/d/ViY", zh.Url);

        var asm = typeof(ExtendedTools).Assembly;
        var resNames = asm.GetManifestResourceNames();
        foreach (string resSuffix in new[] { "cloudtips_qr.png", "tribute_web_qr.png" })
        {
            string? fullName = resNames.FirstOrDefault(n => n.EndsWith(resSuffix, StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(fullName);
            using var stream = asm.GetManifestResourceStream(fullName!);
            Assert.NotNull(stream);
            using var bmp = new Bitmap(stream!);
            Assert.Equal(bmp.Width, bmp.Height);
            Assert.True(bmp.Width >= 200);

            // Проверка чисто-белой тихой зоны по углам.
            Color tl = bmp.GetPixel(0, 0);
            Color br = bmp.GetPixel(bmp.Width - 1, bmp.Height - 1);
            Assert.True(tl.R >= 250 && tl.G >= 250 && tl.B >= 250);
            Assert.True(br.R >= 250 && br.G >= 250 && br.B >= 250);
        }
    }

    [Fact]
    public void Localizer_SetUserLanguage_PersistsAndRespectsTestOverride()
    {
        string prev = HardwareSettings.AppLanguageOverride;
        AppLanguage? prevTestOverride = L.OverrideForTests;
        try
        {
            Assert.Equal(AppLanguage.Russian, L.ParseOverride("ru"));
            Assert.Equal(AppLanguage.English, L.ParseOverride("en"));
            Assert.Equal(AppLanguage.Chinese, L.ParseOverride("zh"));
            Assert.Null(L.ParseOverride("auto"));

            L.OverrideForTests = null;
            L.SetUserLanguage("en");
            Assert.Equal(AppLanguage.English, L.Current);
            Assert.Equal("en", L.GetUserLanguageCode());

            L.SetUserLanguage("zh");
            Assert.Equal(AppLanguage.Chinese, L.Current);
            Assert.Equal("zh", L.GetUserLanguageCode());

            L.OverrideForTests = AppLanguage.Russian;
            Assert.Equal(AppLanguage.Russian, L.Current);
        }
        finally
        {
            L.OverrideForTests = prevTestOverride;
            L.SetUserLanguage(prev);
        }
    }

    [Fact]
    public void ToastPopup_EmphasizeMarkedLine_HasIdenticalWidthAndHeightAcrossAllAudioDevices()
    {
        Exception? staEx = null;
        var t = new Thread(() =>
        {
            try
            {
                var endpoints = new AudioOutputEndpoint[]
                {
                    new("id1", "Speakers", AudioEndpointKind.Speakers),
                    new("id2", "P275MV MAX -2 (3- HD Audio Driver for Display Audio)", AudioEndpointKind.Speakers),
                    new("id3", "BT", AudioEndpointKind.Headphones),
                    new("id4", "Virtual Speakers (AudioRelay)", AudioEndpointKind.Speakers)
                };

                var sizes = new List<Size>(endpoints.Length);
                for (int i = 0; i < endpoints.Length; i++)
                {
                    string body = AudioOutputSwitchService.FormatOsdList(endpoints, i, maxVisible: 5);
                    using var toast = ToastPopup.CreateForLayoutTest(
                        "MagicTray",
                        body,
                        icon: ToastIconKind.AudioSpeakers,
                        emphasizeMarkedLine: true);
                    _ = toast.Handle;
                    using var bmp = toast.RenderToBitmapForTest();
                    Assert.True(bmp.Width > 0 && bmp.Height > 0);
                    sizes.Add(toast.ClientSize);
                }

                for (int i = 1; i < sizes.Count; i++)
                    Assert.Equal(sizes[0], sizes[i]);
            }
            catch (Exception ex) { staEx = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(staEx);
    }
}
