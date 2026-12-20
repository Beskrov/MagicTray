// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Drawing;
using Xunit;

namespace MagicTray.Tests;

public sealed class V168PatchTests
{
    [Fact]
    public void BatteryProtectionController_DisabledRetriesAndVerifies0x1103()
    {
        int writeCalls = 0;
        var written = new List<(int Start, int End)>();
        int readAttempt = 0;

        BatteryProtectionController.ApplyModeWithVerification(
            BatteryProtectionMode.Disabled,
            (s, e) =>
            {
                writeCalls++;
                written.Add((s, e));
                if (writeCalls == 2)
                    throw new InvalidOperationException("transient WMI error");
            },
            () =>
            {
                readAttempt++;
                return readAttempt == 1 ? (0, 0) : (0, 100);
            },
            static _ => { });

        Assert.Equal((0, 0), written[0]);
        Assert.Equal((0, 100), written[^1]);
        Assert.Equal(4, writeCalls); // (0,0), fail (0,100), read (0,0) (0,100), read (0,100)
    }

    [Fact]
    public void BatteryProtectionController_DisabledThrowsIfStuckAtZeroZero()
    {
        Assert.Throws<InvalidOperationException>(() =>
            BatteryProtectionController.ApplyModeWithVerification(
                BatteryProtectionMode.Disabled,
                static (_, _) => { },
                static () => (0, 0),
                static _ => { }));
    }

    [Fact]
    public void TrayIconPowerState_GreenOnlyWhenAutoBatterySaverActiveOffAc()
    {
        Assert.Equal(TrayIconPowerVisualState.Performance,
            MagicTrayContext.ResolveTrayIconPowerState(performanceActive: true, hunterActive: false, onAc: false, batterySaverActive: true));
        Assert.Equal(TrayIconPowerVisualState.Performance,
            MagicTrayContext.ResolveTrayIconPowerState(performanceActive: false, hunterActive: true, onAc: false, batterySaverActive: true));
        Assert.Equal(TrayIconPowerVisualState.Quiet,
            MagicTrayContext.ResolveTrayIconPowerState(performanceActive: false, hunterActive: false, onAc: false, batterySaverActive: true));
        Assert.Equal(TrayIconPowerVisualState.Smart,
            MagicTrayContext.ResolveTrayIconPowerState(performanceActive: false, hunterActive: false, onAc: true, batterySaverActive: true));
        Assert.Equal(TrayIconPowerVisualState.Smart,
            MagicTrayContext.ResolveTrayIconPowerState(performanceActive: false, hunterActive: false, onAc: false, batterySaverActive: false));
    }

    [Fact]
    public void ShellTrayIcon_ExtractTrayEventCode_HandlesV0AndV4Correctly()
    {
        // v0/v3: wParam = uID (1), lParam = WM_MBUTTONUP (0x0208)
        Assert.Equal(0x0208, ShellTrayIcon.ExtractTrayEventCode(new IntPtr(1), new IntPtr(0x0208), version4: false));
        Assert.Equal(0, ShellTrayIcon.ExtractTrayEventCode(new IntPtr(99), new IntPtr(0x0208), version4: false));

        // v4: lParam = LOWORD(event) | HIWORD(uID)
        IntPtr v4Packed = new((1 << 16) | 0x0202);
        Assert.Equal(0x0202, ShellTrayIcon.ExtractTrayEventCode(IntPtr.Zero, v4Packed, version4: true));
    }

    [Fact]
    public void TrayMiddleClickAction_MigratesLegacyValuesSafely()
    {
        Assert.Equal(TrayMiddleClickAction.ProfilePicker, HardwareSettings.ParseTrayMiddleClickAction("CycleProfiles"));
        Assert.Equal(TrayMiddleClickAction.ProfilePicker, HardwareSettings.ParseTrayMiddleClickAction("profile_cycle"));
        Assert.Equal(TrayMiddleClickAction.ProfilePicker, HardwareSettings.ParseTrayMiddleClickAction("1"));
        Assert.Equal(TrayMiddleClickAction.Off, HardwareSettings.ParseTrayMiddleClickAction("ToggleMicMute"));
        Assert.Equal(TrayMiddleClickAction.Off, HardwareSettings.ParseTrayMiddleClickAction("mic_mute"));
        Assert.Equal(TrayMiddleClickAction.Off, HardwareSettings.ParseTrayMiddleClickAction("ToggleRefreshRate"));
        Assert.Equal(TrayMiddleClickAction.Off, HardwareSettings.ParseTrayMiddleClickAction("OpenDeck"));
        Assert.Equal(TrayMiddleClickAction.ClipboardHistory, HardwareSettings.ParseTrayMiddleClickAction("ClipboardHistory"));
        Assert.Equal(TrayMiddleClickAction.AudioOutputCycle, HardwareSettings.ParseTrayMiddleClickAction("audio_output_cycle"));
        Assert.Equal(TrayMiddleClickAction.ScreenOff, HardwareSettings.ParseTrayMiddleClickAction("screen_off"));
        Assert.Equal(TrayMiddleClickAction.CleaningMode, HardwareSettings.ParseTrayMiddleClickAction("CleaningMode"));
        Assert.Equal(TrayMiddleClickAction.ToggleKeepAwake, HardwareSettings.ParseTrayMiddleClickAction("4"));
    }

    [Fact]
    public void TrayDefaults_AreUsefulAndDoNotDuplicateMainMenuActions()
    {
        Assert.Equal(TrayMiddleClickAction.ProfilePicker, HardwareSettings.ParseTrayMiddleClickAction(null));
        Assert.Equal(TrayMiddleClickAction.Off, HardwareSettings.ParseTrayMiddleClickAction("Off"));

        var header = TrayMenuVisibility.ParseQuickHeaderIds(null);
        Assert.Equal(new[] { "circle_search", "live_mini_monitor", "comfort_display", "fan_noise_tester", "screen_off" }, header);
        Assert.Equal(5, header.Count);

        var layout = TrayMenuVisibility.ParseLayout(null);
        Assert.Equal(TrayMenuPlacement.Main, layout["perf_profiles"]);
        Assert.Equal(TrayMenuPlacement.Main, layout["keep_awake"]);
        Assert.Equal(TrayMenuPlacement.Extra, layout["clipboard_history"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["circle_search"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["live_mini_monitor"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["fan_noise_tester"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["comfort_display"]);
        Assert.Equal(TrayMenuPlacement.Hidden, layout["blackout_curtain"]);
    }

    [Fact]
    public void HardwareHealthCheckService_FormatDiskStatusLine_PreservesDetailsWhenHealthy()
    {
        var prev = L.OverrideForTests;
        try
        {
            L.OverrideForTests = AppLanguage.Russian;
            var okDisk = new HardwareHealthCheckService.DiskStatus("WD PC SN740", "OK (ресурс 97%, 63.5 TBW, 5825 ч, 39 °C)", Warning: false, Details: "ресурс 97%, 63.5 TBW, 5825 ч, 39 °C");
            string line = HardwareHealthCheckService.FormatDiskStatusLine(okDisk);
            Assert.Contains("исправен", line);
            Assert.Contains("ресурс 97%", line);
            Assert.Contains("63.5 TBW", line);
            Assert.Contains("39 °C", line);

            var warnDisk = new HardwareHealthCheckService.DiskStatus("SSD", "SMART WARNING", Warning: true, Details: "75 °C");
            Assert.StartsWith("⚠", HardwareHealthCheckService.FormatDiskStatusLine(warnDisk));
        }
        finally
        {
            L.OverrideForTests = prev;
        }
    }

    [Fact]
    public void ProfilePickerPopup_CaptionUpdatesOnHover_AndFitsAcrossDpiAndLanguages()
    {
        var prevLang = L.OverrideForTests;
        var prevDpi = ThemePalette.DpiScaleOverrideForTest;
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            try
            {
                foreach (var scale in new[] { 1.0f, 1.25f, 1.5f, 1.75f, 2.0f })
                {
                    ThemePalette.DpiScaleOverrideForTest = scale;
                    foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.English, AppLanguage.Chinese })
                    {
                        L.OverrideForTests = lang;
                        using var popup = ProfilePickerPopup.CreateForLayoutTest();
                        _ = popup.Handle;
                        int baseWidth = popup.Width;
                        string activeCaption = popup.CaptionTextForTest;
                        Assert.False(string.IsNullOrWhiteSpace(activeCaption));

                        popup.SimulateButtonHoverForTest(2);
                        Assert.Equal(L.T("Игровой", "Gaming", "游戏"), popup.CaptionTextForTest);

                        // Long profile name must truncate inside the caption without stretching popup width.
                        popup.SimulateButtonHoverForTest(4);
                        Assert.Contains(L.T("Очень длинное", "Very long", "非常长"), popup.CaptionTextForTest);
                        Assert.Equal(baseWidth, popup.Width);

                        // Reset button caption + leave restores active profile caption.
                        popup.SimulateButtonHoverForTest(5);
                        Assert.Equal(L.T("Сбросить профиль", "Clear profile", "清除配置"), popup.CaptionTextForTest);

                        popup.SimulateHoverLeaveForTest();
                        Assert.Equal(activeCaption, popup.CaptionTextForTest);

                        var issues = ThemePalette.InspectLayoutOverflow(popup);
                        Assert.True(issues.Count == 0, $"[{lang} @ {scale}x] ProfilePickerPopup overflow: " + string.Join("; ", issues.Select(i => $"{i.ControlPath}: {i.Reason}")));
                    }
                }
            }
            catch (Exception ex)
            {
                staException = ex;
            }
            finally
            {
                L.OverrideForTests = prevLang;
                ThemePalette.DpiScaleOverrideForTest = prevDpi;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(staException);
    }

    [Fact]
    public void PowerModeEventService_RapidAudioCycleDebounce_AcceptsFastTapsAndSuppressesBounce()
    {
        int audioDebounce = PowerModeEventService.ResolveFnKeyDebounceMs(isRapidAudioCycle: true);
        int defaultDebounce = PowerModeEventService.ResolveFnKeyDebounceMs(isRapidAudioCycle: false);
        Assert.Equal(40, audioDebounce);
        Assert.Equal(400, defaultDebounce);

        long lastFast = -audioDebounce;
        Assert.True(PowerModeEventService.AcceptWithDebounceForTest(ref lastFast, 0, audioDebounce));
        Assert.False(PowerModeEventService.AcceptWithDebounceForTest(ref lastFast, 20, audioDebounce));
        Assert.True(PowerModeEventService.AcceptWithDebounceForTest(ref lastFast, 120, audioDebounce));
        Assert.True(PowerModeEventService.AcceptWithDebounceForTest(ref lastFast, 220, audioDebounce));

        long lastNormal = -defaultDebounce;
        Assert.True(PowerModeEventService.AcceptWithDebounceForTest(ref lastNormal, 0, defaultDebounce));
        Assert.False(PowerModeEventService.AcceptWithDebounceForTest(ref lastNormal, 120, defaultDebounce));
    }

    [Fact]
    public void ExperimentalFnTriggers_ResolveRuleCooldownMs_ShortensOnlyAudioCycle()
    {
        Assert.Equal(40, ExperimentalFnTriggers.ResolveRuleCooldownMs([new ExperimentalFnTriggers.FnTriggerActionStep { ActionId = "audio_output_cycle" }]));
        Assert.Equal(40, ExperimentalFnTriggers.ResolveRuleCooldownMs([new ExperimentalFnTriggers.FnTriggerActionStep { ActionId = "audio_input_cycle" }]));
        Assert.Equal(450, ExperimentalFnTriggers.ResolveRuleCooldownMs([new ExperimentalFnTriggers.FnTriggerActionStep { ActionId = "cleaning_mode" }]));
    }

    [Fact]
    public void WindowsOcrBridge_SelectOcrWordsText_JoinsLinesAndHandlesReverseDrag()
    {
        var words = new List<OcrWordBox>
        {
            new("Hello", new RectangleF(10, 10, 40, 18), 0),
            new("world", new RectangleF(56, 10, 42, 18), 0),
            new("Line", new RectangleF(10, 34, 34, 18), 1),
            new("two", new RectangleF(50, 34, 30, 18), 1)
        };

        Assert.Equal("Hello world" + Environment.NewLine + "Line", WindowsOcrBridge.SelectOcrWordsText(words, 0, 2));
        Assert.Equal("world" + Environment.NewLine + "Line two", WindowsOcrBridge.SelectOcrWordsText(words, 3, 1));
        Assert.Equal(1, WindowsOcrBridge.HitTestOcrWord(words, new PointF(65, 19)));
        Assert.Equal(-1, WindowsOcrBridge.HitTestOcrWord(words, new PointF(200, 200)));
        Assert.Equal(2, WindowsOcrBridge.HitTestOcrWordOrNearest(words, new PointF(12, 36)));
    }

    [Fact]
    public void CircleToSearch_CopyAndOptionallySave_RespectsToggleWithoutSideEffects()
    {
        int saveCount = 0;
        var off = CircleToSearchService.CopyAndOptionallySave(
            alsoSave: false,
            () => true,
            () => { saveCount++; return @"C:\Shots\a.png"; });
        Assert.True(off.Copied);
        Assert.Null(off.SavedPath);
        Assert.Equal(0, saveCount);

        var on = CircleToSearchService.CopyAndOptionallySave(
            alsoSave: true,
            () => true,
            () => { saveCount++; return @"C:\Shots\b.png"; });
        Assert.True(on.Copied);
        Assert.Equal(@"C:\Shots\b.png", on.SavedPath);
        Assert.Equal(1, saveCount);

        var fail = CircleToSearchService.CopyAndOptionallySave(
            alsoSave: true,
            () => false,
            () => { saveCount++; return @"C:\Shots\c.png"; });
        Assert.False(fail.Copied);
        Assert.Null(fail.SavedPath);
        Assert.Equal(1, saveCount);
    }

    [Fact]
    public void StyledTrayMenuPopup_FlattenEntriesToTwoLevels_RemovesThirdLevelWithoutLosingLeaves()
    {
        var level3 = new List<CapturedTrayMenuEntry>
        {
            new("Leaf A", true, false, false, static () => { }, null, null),
            new("Leaf B", true, true, false, static () => { }, null, null)
        };
        var level2 = new List<CapturedTrayMenuEntry>
        {
            new("Direct Leaf", true, false, false, static () => { }, null, null),
            new("Nested Group", true, false, false, null, level3, "Group tip")
        };
        var root = new List<CapturedTrayMenuEntry>
        {
            new("Top Section", true, false, false, null, level2, null)
        };

        var flattened = StyledTrayMenuPopup.FlattenEntriesToTwoLevels(root);
        Assert.Single(flattened);
        var children = Assert.IsAssignableFrom<IReadOnlyList<CapturedTrayMenuEntry>>(flattened[0].Children);
        Assert.All(children, c => Assert.Null(c.Children));
        Assert.Contains(children, c => c.Text == "Direct Leaf");
        Assert.Contains(children, c => c.Text == "Nested Group" && !c.Enabled);
        Assert.Contains(children, c => c.Text == "Leaf A");
        Assert.Contains(children, c => c.Text == "Leaf B" && c.Checked);
    }

    [Fact]
    public void StyledTrayMenuPopup_AutoScrollsExpandedSubMenu_AndHandlesXButton1Back()
    {
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            var prevDpi = ThemePalette.DpiScaleOverrideForTest;
            try
            {
                ThemePalette.DpiScaleOverrideForTest = 1.0f;
                var entries = new List<CapturedTrayMenuEntry>();
                for (int i = 0; i < 28; i++)
                    entries.Add(new($"Item {i}", true, false, false, static () => { }, null, null));

                var subChildren = new List<CapturedTrayMenuEntry>
                {
                    new("Sub 1", true, false, false, static () => { }, null, null),
                    new("Sub 2", true, false, false, static () => { }, null, null),
                    new("Sub 3", true, false, false, static () => { }, null, null)
                };
                entries.Add(new("Bottom Group", true, false, false, null, subChildren, null));

                using var popup = new StyledTrayMenuPopup(
                    [],
                    [],
                    entries,
                    static () => { },
                    static () => { },
                    static () => { },
                    startupEnabled: false,
                    static () => { },
                    scheduleAction: null);
                _ = popup.Handle;

                Assert.False(popup.HandleXButton1BackForTest());
                Assert.False(popup.IsDisposed);

                popup.OpenSubMenuForTest("Bottom Group", subChildren);
                Assert.Equal(1, popup.NavigationDepthForTest);
                Assert.True(popup.ScrollOffsetForTest > 0, $"Expected auto-scroll > 0 for bottom submenu, got {popup.ScrollOffsetForTest}");

                Assert.True(popup.HandleXButton1BackForTest());
                Assert.Equal(0, popup.NavigationDepthForTest);
                Assert.False(popup.HandleXButton1BackForTest());
                Assert.False(popup.IsDisposed);
            }
            catch (Exception ex)
            {
                staException = ex;
            }
            finally
            {
                ThemePalette.DpiScaleOverrideForTest = prevDpi;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(staException);
    }

    [Fact]
    public void WindowsOcrBridge_PrepareBitmapWithPadding_ScalesSmallCropAndMapsBackExactly()
    {
        using var small = new Bitmap(200, 60);
        using (var g = Graphics.FromImage(small))
            g.Clear(Color.FromArgb(24, 28, 36));

        var prep = WindowsOcrBridge.PrepareBitmapWithPaddingForOcr(small);
        using (prep.Bitmap)
        {
            Assert.Equal(16, prep.PadX);
            Assert.Equal(16, prep.PadY);
            Assert.Equal(200 * 2 + 32, prep.Bitmap.Width);
            Assert.Equal(60 * 2 + 32, prep.Bitmap.Height);
            Assert.Equal(0.5f, prep.ScaleX, precision: 3);
            Assert.Equal(0.5f, prep.ScaleY, precision: 3);

            // A word at source (20, 10, 80, 20) sits at (56, 36, 160, 40) in prepared canvas.
            var mapped = WindowsOcrBridge.MapPreparedRectToSourceRect(
                56f, 36f, 160f, 40f,
                small.Width, small.Height,
                prep.ScaleX, prep.ScaleY, prep.PadX, prep.PadY);
            Assert.Equal(20f, mapped.X, precision: 1);
            Assert.Equal(10f, mapped.Y, precision: 1);
            Assert.Equal(80f, mapped.Width, precision: 1);
            Assert.Equal(20f, mapped.Height, precision: 1);
        }
    }

    [Fact]
    public void CircleToSearch_SelectionFrameProtectionAndSaveMerge_WorkCorrectly()
    {
        var rect = new Rectangle(100, 100, 300, 150);
        Assert.True(CircleToSearchService.ShouldStayInSelectionOnMouseDown(true, false, rect, new Point(150, 150)));
        Assert.False(CircleToSearchService.ShouldStayInSelectionOnMouseDown(true, false, rect, new Point(50, 50)));
        Assert.False(CircleToSearchService.ShouldStayInSelectionOnMouseDown(true, true, rect, new Point(150, 150)));
        Assert.False(CircleToSearchService.ShouldStayInSelectionOnMouseDown(false, false, rect, new Point(150, 150)));

        Exception? staException = null;
        var thread = new Thread(() =>
        {
            var prevLang = L.OverrideForTests;
            try
            {
                L.OverrideForTests = AppLanguage.Russian;
                using var btnCopy = new System.Windows.Forms.Button();
                using var btnSave = new System.Windows.Forms.Button();
                CircleToSearchService.SyncSaveButtonState(btnCopy, btnSave, alsoSave: true);
                Assert.False(btnSave.Visible);
                Assert.Equal("🖼 Копировать и сохранить", btnCopy.Text);

                CircleToSearchService.SyncSaveButtonState(btnCopy, btnSave, alsoSave: false);
                Assert.True(btnSave.Visible);
                Assert.Equal("🖼 Копировать фото", btnCopy.Text);
            }
            catch (Exception ex)
            {
                staException = ex;
            }
            finally
            {
                L.OverrideForTests = prevLang;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(staException);
    }

    [Fact]
    public void TrayCommandPopup_ThemedScrollHost_ShowsHidesAndScrollsWithoutNativeScroll()
    {
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            var prevDpi = ThemePalette.DpiScaleOverrideForTest;
            try
            {
                ThemePalette.DpiScaleOverrideForTest = 1.0f;
                var stack = new System.Windows.Forms.FlowLayoutPanel
                {
                    FlowDirection = System.Windows.Forms.FlowDirection.TopDown,
                    WrapContents = false,
                    AutoSize = true,
                    AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink
                };
                using var host = new TrayCommandPopup.ThemedScrollHost(stack) { Size = new Size(320, 200) };
                Assert.False(host.AutoScroll);

                stack.Controls.Add(new System.Windows.Forms.Panel { Width = 300, Height = 100 });
                _ = host.Handle;
                host.SyncScrollMetrics();
                Assert.False(host.ScrollBarVisible);

                stack.Controls.Add(new System.Windows.Forms.Panel { Width = 300, Height = 400 });
                host.SyncScrollMetrics();
                Assert.True(host.ScrollBarVisible);
                Assert.Equal(host.Width, host.ViewportWidth + host.TrackWidth);

                host.HandleWheelDelta(-120);
                Assert.True(host.ScrollOffset > 0);
                int expectedMax = Math.Max(0, Math.Max(stack.Height, stack.PreferredSize.Height) - 200);
                host.ApplyScrollOffset(10000);
                Assert.Equal(expectedMax, host.ScrollOffset);
                host.ApplyScrollOffset(-100);
                Assert.Equal(0, host.ScrollOffset);
            }
            catch (Exception ex)
            {
                staException = ex;
            }
            finally
            {
                ThemePalette.DpiScaleOverrideForTest = prevDpi;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(staException);
    }

    [Fact]
    public void CircleToSearch_SelectionContextMenuSpec_MatchesStateAndSaveToggle()
    {
        Assert.Equal(
            [
                CircleToSearchService.SelectionMenuItemKind.CopySelectedText,
                CircleToSearchService.SelectionMenuItemKind.SelectAllText
            ],
            CircleToSearchService.BuildSelectionContextMenuSpec(hasSelectedText: true, hasRecognizedText: true, alsoSaveOnCopy: false));

        Assert.Equal(
            [
                CircleToSearchService.SelectionMenuItemKind.CopySelectedText,
                CircleToSearchService.SelectionMenuItemKind.SelectAllText
            ],
            CircleToSearchService.BuildSelectionContextMenuSpec(hasSelectedText: true, hasRecognizedText: true, alsoSaveOnCopy: true));

        Assert.Equal(
            [
                CircleToSearchService.SelectionMenuItemKind.CopyAllText,
                CircleToSearchService.SelectionMenuItemKind.SelectAllText
            ],
            CircleToSearchService.BuildSelectionContextMenuSpec(hasSelectedText: false, hasRecognizedText: true, alsoSaveOnCopy: false));

        Assert.Equal(
            [
                CircleToSearchService.SelectionMenuItemKind.CopyAllText,
                CircleToSearchService.SelectionMenuItemKind.SelectAllText
            ],
            CircleToSearchService.BuildSelectionContextMenuSpec(hasSelectedText: false, hasRecognizedText: true, alsoSaveOnCopy: true));

        Assert.Equal(
            [
                CircleToSearchService.SelectionMenuItemKind.CopyImage,
                CircleToSearchService.SelectionMenuItemKind.SavePng
            ],
            CircleToSearchService.BuildSelectionContextMenuSpec(hasSelectedText: false, hasRecognizedText: false, alsoSaveOnCopy: false));

        Assert.Equal(
            [
                CircleToSearchService.SelectionMenuItemKind.CopyAndSaveImage
            ],
            CircleToSearchService.BuildSelectionContextMenuSpec(hasSelectedText: false, hasRecognizedText: false, alsoSaveOnCopy: true));
    }

    [Fact]
    public void TrayMenuVisibility_NoDefaultDuplicatesInExtra_AndV168ActionsRegistered()
    {
        var defaults = TrayMenuVisibility.ParseLayout(null);
        string[] deduped = ["charge_turbo", "remote_work", "builtin_display", "fn_keys", "custom_hotkeys"];
        foreach (string id in deduped)
            Assert.Equal(TrayMenuPlacement.Hidden, defaults[id]);

        Assert.Equal("power", TrayMenuVisibility.Sections.Single(s => s.Id == "remote_work").Group);
        Assert.Equal("tools", TrayMenuVisibility.Sections.Single(s => s.Id == "text_layout").Group);
        Assert.DoesNotContain("Эксперим", TrayMenuVisibility.Sections.Single(s => s.Id == "deck_constructor").Ru);

        string[] v168QuickIds = ["audio_output_cycle", "audio_input_cycle", "cleaning_mode", "win_screen_record"];
        foreach (string id in v168QuickIds)
        {
            Assert.Contains(TrayMenuVisibility.Sections, s => s.Id == id);
            Assert.Contains(TrayMenuVisibility.QuickHeaderOptions, o => o.Id == id);
        }

        // Flattening skips empty headers, blank rows, and trailing/leading separators.
        var messy = new List<CapturedTrayMenuEntry>
        {
            new("Parent", true, false, false, null,
            [
                new("", false, false, true, null, null, null),
                new("   ", true, false, false, static () => { }, null, null),
                new("Empty Sub", true, false, false, null, [new("", false, false, true, null, null, null)], null),
                new("   ", true, false, false, null, [new("Valid Leaf", true, false, false, static () => { }, null, null)], null)
            ], null)
        };
        var flat = StyledTrayMenuPopup.FlattenEntriesToTwoLevels(messy);
        var ch = Assert.IsAssignableFrom<IReadOnlyList<CapturedTrayMenuEntry>>(flat[0].Children);
        Assert.Single(ch);
        Assert.Equal("Valid Leaf", ch[0].Text);
    }

    [Fact]
    public void AppearanceSettingsDialog_CyclingAllIconStylesRepeatedly_NeverDisposesVisiblePreviewOrCache()
    {
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            var prevStyle = HardwareSettings.ExperimentalTrayIconStyle;
            try
            {
                static IEnumerable<T> FindControls<T>(System.Windows.Forms.Control root) where T : System.Windows.Forms.Control
                {
                    foreach (System.Windows.Forms.Control child in root.Controls)
                    {
                        if (child is T typed)
                            yield return typed;
                        foreach (var nested in FindControls<T>(child))
                            yield return nested;
                    }
                }

                var cachedQuiet = TrayIconFactory.Create(TrayIconPowerVisualState.Quiet, updateAvailable: false, styleOverride: TrayIconStyle.ClassicM);
                var cachedSmart = TrayIconFactory.Create(TrayIconPowerVisualState.Smart, updateAvailable: false, styleOverride: TrayIconStyle.ClassicM);

                using var dlg = AppearanceSettingsDialog.BuildDialogForTest(includeAllStylesForTest: true);
                dlg.Show();
                var initialSize = dlg.Size;

                // Locate the tray icon selector combo deterministically by its ClassicM item label.
                string classicLabel = TrayIconFactory.GetIconStyleLabel(TrayIconStyle.ClassicM);
                var combos = FindControls<System.Windows.Forms.ComboBox>(dlg).ToList();
                var iconCombo = Assert.Single(combos, c => c.Items.Cast<object>().Any(it => string.Equals(it?.ToString(), classicLabel, StringComparison.Ordinal)));
                Assert.True(iconCombo.Items.Count >= 3, $"Expected all icon styles in combo, got {iconCombo.Items.Count}");

                for (int round = 0; round < 3; round++)
                {
                    for (int idx = 0; idx < iconCombo.Items.Count; idx++)
                    {
                        iconCombo.SelectedIndex = idx;
                        Assert.Equal(initialSize, dlg.Size);
                        CheckAndRender(dlg);
                    }
                    for (int idx = iconCombo.Items.Count - 1; idx >= 0; idx--)
                    {
                        iconCombo.SelectedIndex = idx;
                        Assert.Equal(initialSize, dlg.Size);
                        CheckAndRender(dlg);
                    }
                }

                // Cached factory icons must remain completely valid after closing the dialog.
                dlg.Close();
                Assert.True(cachedQuiet.Width > 0 && cachedQuiet.Height > 0);
                Assert.True(cachedSmart.Width > 0 && cachedSmart.Height > 0);

                static void CheckAndRender(System.Windows.Forms.Form form)
                {
                    foreach (var pb in FindControls<System.Windows.Forms.PictureBox>(form))
                    {
                        if (pb.Visible)
                        {
                            Assert.NotNull(pb.Image);
                            Assert.True(pb.Image!.Width > 0 && pb.Image.Height > 0);
                        }
                    }
                    using var snapshot = new Bitmap(Math.Max(1, form.Width), Math.Max(1, form.Height));
                    form.DrawToBitmap(snapshot, new Rectangle(0, 0, snapshot.Width, snapshot.Height));
                }
            }
            catch (Exception ex)
            {
                staException = ex;
            }
            finally
            {
                HardwareSettings.ExperimentalTrayIconStyle = prevStyle;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(staException);
    }

    [Fact]
    public void PowerReconciliation_CoversStartupBattery_StartupAcRestore_ResumeSwap_AndNoOps()
    {
        // 1. Boot on battery after shutdown on AC -> apply battery saver.
        Assert.Equal(
            MagicTrayContext.PowerReconciliationAction.ApplyBatterySaver,
            MagicTrayContext.DecidePowerReconciliation(
                onAc: false,
                autoPowerEnabled: true,
                hasPendingAutoAcRestore: false,
                hasBatteryScenarioTrigger: false,
                hasAcScenarioTrigger: false,
                isShiftSafeStartup: false,
                isActiveConsoleSession: true));

        // 1b. If an OnBattery scenario trigger exists, AutoPowerMode yields to SystemProfileService (no race).
        Assert.Equal(
            MagicTrayContext.PowerReconciliationAction.None,
            MagicTrayContext.DecidePowerReconciliation(
                onAc: false,
                autoPowerEnabled: true,
                hasPendingAutoAcRestore: false,
                hasBatteryScenarioTrigger: true,
                hasAcScenarioTrigger: false,
                isShiftSafeStartup: false,
                isActiveConsoleSession: true));

        // 2. Boot on AC with leftover HasPendingAutoAcRestore -> restore AC settings.
        Assert.Equal(
            MagicTrayContext.PowerReconciliationAction.RestoreAcSettings,
            MagicTrayContext.DecidePowerReconciliation(
                onAc: true,
                autoPowerEnabled: true,
                hasPendingAutoAcRestore: true,
                hasBatteryScenarioTrigger: false,
                hasAcScenarioTrigger: false,
                isShiftSafeStartup: false,
                isActiveConsoleSession: true));

        // 3. Resume with power swapped AC -> Battery (no restore flag yet) -> apply battery saver;
        //    and Battery -> AC (with restore flag) -> restore AC settings.
        Assert.Equal(
            MagicTrayContext.PowerReconciliationAction.ApplyBatterySaver,
            MagicTrayContext.DecidePowerReconciliation(
                onAc: false,
                autoPowerEnabled: true,
                hasPendingAutoAcRestore: false,
                hasBatteryScenarioTrigger: false,
                hasAcScenarioTrigger: false,
                isShiftSafeStartup: false,
                isActiveConsoleSession: true));
        Assert.Equal(
            MagicTrayContext.PowerReconciliationAction.RestoreAcSettings,
            MagicTrayContext.DecidePowerReconciliation(
                onAc: true,
                autoPowerEnabled: false,
                hasPendingAutoAcRestore: true,
                hasBatteryScenarioTrigger: false,
                hasAcScenarioTrigger: false,
                isShiftSafeStartup: false,
                isActiveConsoleSession: true));

        // 4. No redundant trigger when state already matches current power line (or in Shift-safe / inactive session).
        Assert.Equal(
            MagicTrayContext.PowerReconciliationAction.None,
            MagicTrayContext.DecidePowerReconciliation(
                onAc: false,
                autoPowerEnabled: true,
                hasPendingAutoAcRestore: true,
                hasBatteryScenarioTrigger: false,
                hasAcScenarioTrigger: false,
                isShiftSafeStartup: false,
                isActiveConsoleSession: true));
        Assert.Equal(
            MagicTrayContext.PowerReconciliationAction.None,
            MagicTrayContext.DecidePowerReconciliation(
                onAc: true,
                autoPowerEnabled: true,
                hasPendingAutoAcRestore: false,
                hasBatteryScenarioTrigger: false,
                hasAcScenarioTrigger: false,
                isShiftSafeStartup: false,
                isActiveConsoleSession: true));
        Assert.Equal(
            MagicTrayContext.PowerReconciliationAction.None,
            MagicTrayContext.DecidePowerReconciliation(
                onAc: false,
                autoPowerEnabled: true,
                hasPendingAutoAcRestore: false,
                hasBatteryScenarioTrigger: false,
                hasAcScenarioTrigger: false,
                isShiftSafeStartup: true,
                isActiveConsoleSession: true));
        Assert.Equal(
            MagicTrayContext.PowerReconciliationAction.None,
            MagicTrayContext.DecidePowerReconciliation(
                onAc: false,
                autoPowerEnabled: true,
                hasPendingAutoAcRestore: false,
                hasBatteryScenarioTrigger: false,
                hasAcScenarioTrigger: false,
                isShiftSafeStartup: false,
                isActiveConsoleSession: false));
    }

    [Fact]
    public void AutoBatteryRestore_PersistsLinkedProfileSlots_AndMaintainsLegacyCompat()
    {
        var onlyProfile = new HardwareSettings.AutoBatteryRestoreSnapshot(
            DisabledDgpu: false,
            PreviousRefreshHz: 0,
            PreviousIgpuMode: null,
            EnabledDrr: false,
            PreviousAdaptiveBrightness: null,
            PreviousBrightness: -1,
            AppliedBatteryProfileSlot: 2,
            PreviousProfileSlot: -1);
        Assert.True(onlyProfile.HasAnyPending);

        string raw = HardwareSettings.SerializeAutoBatteryRestore(onlyProfile);
        Assert.Contains("prof=2", raw);
        Assert.Contains("prevprof=-1", raw);
        Assert.Equal(onlyProfile, HardwareSettings.ParseAutoBatteryRestore(raw));

        var withAllFields = new HardwareSettings.AutoBatteryRestoreSnapshot(
            DisabledDgpu: true,
            PreviousRefreshHz: 165,
            PreviousIgpuMode: GpuController.IntegratedGpuPowerMode.Balanced,
            EnabledDrr: true,
            PreviousAdaptiveBrightness: false,
            PreviousBrightness: 70,
            AppliedBatteryProfileSlot: 3,
            PreviousProfileSlot: 0);
        Assert.Equal(withAllFields, HardwareSettings.ParseAutoBatteryRestore(HardwareSettings.SerializeAutoBatteryRestore(withAllFields)));

        // Legacy 6-field strings remain readable with null profile slots.
        var legacy = HardwareSettings.ParseAutoBatteryRestore("dgpu=1;hz=120;igpu=0;drr=0;als=-1;bright=50");
        Assert.True(legacy.DisabledDgpu);
        Assert.Equal(120, legacy.PreviousRefreshHz);
        Assert.Null(legacy.AppliedBatteryProfileSlot);
        Assert.Null(legacy.PreviousProfileSlot);

        // Orphan prevprof without prof is cleared.
        var orphan = HardwareSettings.ParseAutoBatteryRestore("dgpu=0;hz=0;igpu=-1;drr=0;als=-1;bright=-1;prevprof=1");
        Assert.False(orphan.HasAnyPending);
        Assert.Null(orphan.PreviousProfileSlot);

        // Out-of-range profile slot is rejected safely.
        var invalidSlot = HardwareSettings.ParseAutoBatteryRestore("prof=9;prevprof=2");
        Assert.False(invalidSlot.HasAnyPending);
        Assert.Null(invalidSlot.AppliedBatteryProfileSlot);
        Assert.Null(invalidSlot.PreviousProfileSlot);
    }

    [Fact]
    public void StyledTrayMenuPopup_ComputeFlyoutBounds_FlipsLeftNearEdgeAndClampsVertically()
    {
        var wa = new Rectangle(0, 0, 1920, 1032);

        // Enough room on the right -> opens to the right aligned to anchor row.
        var rightRect = StyledTrayMenuPopup.ComputeFlyoutBounds(
            mainBounds: new Rectangle(400, 300, 280, 420),
            anchorScreenTop: 380,
            flyoutSize: new Size(240, 180),
            workingArea: wa,
            gapPx: 4,
            edgePad: 8,
            alignPad: 4);
        Assert.Equal(684, rightRect.X);
        Assert.Equal(376, rightRect.Y);
        Assert.True(wa.Contains(rightRect));

        // Near right edge (typical tray position) -> flips cleanly to the left.
        var leftRect = StyledTrayMenuPopup.ComputeFlyoutBounds(
            mainBounds: new Rectangle(1620, 560, 280, 460),
            anchorScreenTop: 940,
            flyoutSize: new Size(240, 220),
            workingArea: wa,
            gapPx: 4,
            edgePad: 8,
            alignPad: 4);
        Assert.Equal(1376, leftRect.X);
        Assert.Equal(804, leftRect.Y);
        Assert.True(wa.Contains(leftRect));
    }

    [Fact]
    public void StyledTrayMenuPopup_HoverFlyout_PreservesInlineDrillDownAndXButton1ClosesFlyoutFirst()
    {
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            try
            {
                var child = new CapturedTrayMenuEntry("Child Action", Enabled: true, Checked: false, IsSeparator: false, Callback: () => { }, Children: null, Tooltip: null);
                var sub = new CapturedTrayMenuEntry("Submenu", Enabled: true, Checked: false, IsSeparator: false, Callback: null, Children: [child], Tooltip: null);
                using var popup = new StyledTrayMenuPopup([], [], [sub], () => { }, () => { }, () => { }, false, () => { }, null);
                popup.Show();

                Assert.False(popup.IsHoverFlyoutOpenForTest);
                popup.ShowHoverFlyoutForTest(popup, "Submenu", [child]);
                Assert.True(popup.IsHoverFlyoutOpenForTest);
                Assert.Equal("Submenu", popup.ActiveFlyoutTitleForTest);
                Assert.Equal(0, popup.NavigationDepthForTest);

                // XButton1 closes only the hover flyout while keeping the main menu at depth 0.
                Assert.True(popup.HandleXButton1BackForTest());
                Assert.False(popup.IsHoverFlyoutOpenForTest);
                Assert.Equal(0, popup.NavigationDepthForTest);

                // Clicking to drill down inline closes any open flyout and advances navigation depth.
                popup.ShowHoverFlyoutForTest(popup, "Submenu", [child]);
                Assert.True(popup.IsHoverFlyoutOpenForTest);
                popup.OpenSubMenuForTest("Submenu", [child]);
                Assert.False(popup.IsHoverFlyoutOpenForTest);
                Assert.Equal(1, popup.NavigationDepthForTest);

                // After the initial 350 ms deactivate grace expires, opening the flyout must NOT trigger ObjectDisposedException.
                // Do not call Application.DoEvents() before opening so the headless focus poll (fg=0) does not close the popup first.
                popup.NavigateBackForTest();
                Thread.Sleep(420);
                popup.ShowHoverFlyoutForTest(popup, "Submenu", [child]);
                Assert.True(popup.IsHoverFlyoutOpenForTest);
                popup.Close();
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
}
