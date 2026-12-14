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
    [InlineData(3500, 2700)]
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
    public void TrayIconFactory_All12Styles_AndNativePopupMenuCheckmark_RenderCleanly()
    {
        var styles = Enum.GetValues<TrayIconStyle>();
        Assert.Equal(12, styles.Length);
        foreach (var style in styles)
        {
            string label = TrayIconFactory.GetIconStyleLabel(style);
            Assert.False(string.IsNullOrWhiteSpace(label));

            using var bmpNormal = TrayIconFactory.CreatePreviewBitmap(style, performanceMode: false, size: 32);
            using var bmpPerf = TrayIconFactory.CreatePreviewBitmap(style, performanceMode: true, size: 32);
            Assert.Equal(32, bmpNormal.Width);
            Assert.Equal(32, bmpNormal.Height);
            Assert.Equal(32, bmpPerf.Width);
            Assert.Equal(32, bmpPerf.Height);

            bool hasVisiblePixels = false;
            for (int y = 0; y < 32 && !hasVisiblePixels; y++)
            for (int x = 0; x < 32 && !hasVisiblePixels; x++)
            {
                if (bmpNormal.GetPixel(x, y).A > 20)
                    hasVisiblePixels = true;
            }
            Assert.True(hasVisiblePixels, $"Style {style} preview rendered blank bitmap.");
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
        Assert.Equal(TrayMenuVisibility.MaxQuickHeaderIcons, defaults.Count);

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
    public void TrayMenuVisibility_IsQuickHeaderCustomizationEnabled_MatchesStyledMenuAndSafeMode()
    {
        Assert.False(TrayMenuVisibility.IsQuickHeaderCustomizationEnabled(styledTrayMenuEnabled: false, isSafeMode: false));
        Assert.False(TrayMenuVisibility.IsQuickHeaderCustomizationEnabled(styledTrayMenuEnabled: false, isSafeMode: true));
        Assert.False(TrayMenuVisibility.IsQuickHeaderCustomizationEnabled(styledTrayMenuEnabled: true, isSafeMode: true));
        Assert.True(TrayMenuVisibility.IsQuickHeaderCustomizationEnabled(styledTrayMenuEnabled: true, isSafeMode: false));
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
}
