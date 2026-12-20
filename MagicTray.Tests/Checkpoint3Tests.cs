// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Drawing;
using Xunit;

namespace MagicTray.Tests;

public sealed class Checkpoint3Tests
{
    [Fact]
    public void CentralKeyboardHook_SendInputSuppressionAndCopilotChord_FollowSafetyRules()
    {
        Assert.False(CentralKeyboardHook.ShouldSuppressOriginalAfterSendInput(0, 4));
        Assert.True(CentralKeyboardHook.ShouldSuppressOriginalAfterSendInput(1, 4));
        Assert.True(CentralKeyboardHook.ShouldSuppressOriginalAfterSendInput(4, 4));

        Assert.True(CentralKeyboardHook.IsSyntheticEvent(new UIntPtr(0x4D545259u)));
        Assert.False(CentralKeyboardHook.IsSyntheticEvent(UIntPtr.Zero));

        const uint vkF23 = 0x86;
        Assert.True(CentralKeyboardHook.IsCopilotChord(vkF23, winDown: true, shiftDown: true, altDown: false, ctrlDown: false));
        Assert.False(CentralKeyboardHook.IsCopilotChord(vkF23, winDown: true, shiftDown: true, altDown: true, ctrlDown: false));
        Assert.False(CentralKeyboardHook.IsCopilotChord(vkF23, winDown: false, shiftDown: true, altDown: false, ctrlDown: false));
        Assert.False(CentralKeyboardHook.IsCopilotChord(0x41, winDown: true, shiftDown: true, altDown: false, ctrlDown: false));
    }

    [Fact]
    public void AudioInputSwitchService_FormatOsdList_MarksMutedAndTruncatesCleanly()
    {
        var prev = L.OverrideForTests;
        try
        {
            var devices = new List<AudioInputEndpoint>
            {
                new("id1", "Built-in Array Microphone", false),
                new("id2", "USB Studio Condenser Microphone Long Name 12345", true),
                new("id3", "BT Headset Mic", false)
            };

            L.OverrideForTests = AppLanguage.Russian;
            string ru = AudioInputSwitchService.FormatOsdList(devices, activeIndex: 1, maxVisible: 5);
            Assert.Contains("▸ USB Studio", ru);
            Assert.Contains("[выкл]", ru);

            L.OverrideForTests = AppLanguage.English;
            string en = AudioInputSwitchService.FormatOsdList(devices, activeIndex: 1, maxVisible: 5);
            Assert.Contains("[muted]", en);

            L.OverrideForTests = AppLanguage.Chinese;
            string zh = AudioInputSwitchService.FormatOsdList(devices, activeIndex: 1, maxVisible: 5);
            Assert.Contains("[静音]", zh);
        }
        finally
        {
            L.OverrideForTests = prev;
        }
    }

    [Fact]
    public void CleaningModeService_ModuleLifecycle_IsIdempotentAndLeavesNoActiveHook()
    {
        using var svc = new CleaningModeService(_ => { });
        Assert.Equal("cleaning_mode", svc.ModuleId);
        Assert.False(svc.IsRunning);

        svc.Stop();
        svc.UnloadContent();
        svc.Dispose();

        Assert.False(svc.IsRunning);
        Assert.False(CentralKeyboardHook.IsHookActive);
    }

    [Fact]
    public void SupportTicker_RespectsSevenDayGraceAndPermanentDismiss()
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        Assert.False(MagicTrayContext.ShouldShowSupportTicker(null, now, dismissed: false));
        Assert.False(MagicTrayContext.ShouldShowSupportTicker(now.AddDays(-6.9), now, dismissed: false));
        Assert.True(MagicTrayContext.ShouldShowSupportTicker(now.AddDays(-7.0), now, dismissed: false));
        Assert.False(MagicTrayContext.ShouldShowSupportTicker(now.AddDays(-30.0), now, dismissed: true));
    }

    [Fact]
    public void StyledTrayMenuPopup_NoSearchBox_KeepsQuickButtonsBright_AndDimsParentRowsInSubmenu()
    {
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            var prevDpi = ThemePalette.DpiScaleOverrideForTest;
            try
            {
                ThemePalette.DpiScaleOverrideForTest = 1.0f;
                var deepChildren = new List<CapturedTrayMenuEntry>
                {
                    new("Deep Leaf", true, true, false, static () => { }, null, null)
                };
                var level1Children = new List<CapturedTrayMenuEntry>
                {
                    new("Level 1 Sibling", true, false, false, static () => { }, null, null),
                    new("Level 1 Group", true, false, false, null, deepChildren, null)
                };
                var rootEntries = new List<CapturedTrayMenuEntry>
                {
                    new("Root Sibling", true, false, false, static () => { }, null, null),
                    new("Root Group", true, false, false, null, level1Children, null)
                };
                var quick = new List<StyledTrayMenuPopup.QuickHeaderItem>
                {
                    new("open_deck", "Deck", static () => { }, IsActive: true),
                    new("dgpu_toggle", "dGPU", static () => { }, IsActive: false)
                };

                using var popup = new StyledTrayMenuPopup(
                    quick,
                    [],
                    rootEntries,
                    static () => { },
                    static () => { },
                    static () => { },
                    startupEnabled: false,
                    static () => { },
                    scheduleAction: null);

                Assert.False(popup.HasSearchTextBoxForTest);
                Assert.True(popup.ListViewportHeightForTest >= 180, $"Expected comfortable list viewport height, got {popup.ListViewportHeightForTest}");
                Assert.Equal(0, popup.QuickButtonDimmedCountForTest);

                popup.OpenSubMenuForTest("Root Group", level1Children);
                Assert.Equal(0, popup.QuickButtonDimmedCountForTest);
                var rowsL1 = popup.GetRowStatesForTest();
                Assert.Contains(rowsL1, r => r.Text == "Root Sibling" && r.IsDimmed && !r.IsExpanded && r.Indent == 0);
                Assert.Contains(rowsL1, r => r.Text == "Root Group" && !r.IsDimmed && r.IsExpanded && r.Indent == 0);
                Assert.Contains(rowsL1, r => r.Text == "Level 1 Sibling" && !r.IsDimmed && r.Indent == 1);

                popup.OpenSubMenuForTest("Level 1 Group", deepChildren);
                Assert.Equal(0, popup.QuickButtonDimmedCountForTest);
                var rowsL2 = popup.GetRowStatesForTest();
                Assert.Contains(rowsL2, r => r.Text == "Root Sibling" && r.IsDimmed && r.Indent == 0);
                Assert.Contains(rowsL2, r => r.Text == "Root Group" && r.IsDimmed && r.IsExpanded && r.Indent == 0);
                Assert.Contains(rowsL2, r => r.Text == "Level 1 Sibling" && r.IsDimmed && r.Indent == 1);
                Assert.Contains(rowsL2, r => r.Text == "Level 1 Group" && !r.IsDimmed && r.IsExpanded && r.Indent == 1);
                Assert.Contains(rowsL2, r => r.Text == "Deep Leaf" && !r.IsDimmed && r.Indent == 2);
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
    public void QrAndUrlDetector_AcceptsSafeHttpUrlsAndRejectsUnsafeSchemes()
    {
        Assert.Equal("https://example.com/docs?a=1", QrAndUrlDetector.ExtractFirstSafeHttpUrl("See https://example.com/docs?a=1."));
        Assert.Equal("http://localhost:8080/test", QrAndUrlDetector.ExtractFirstSafeHttpUrl("(http://localhost:8080/test)"));
        Assert.Null(QrAndUrlDetector.ExtractFirstSafeHttpUrl("javascript:alert(1)"));
        Assert.Null(QrAndUrlDetector.ExtractFirstSafeHttpUrl("file:///C:/Windows/System32/cmd.exe"));
        Assert.Null(QrAndUrlDetector.ExtractFirstSafeHttpUrl("data:text/html,<script>alert(1)</script>"));
        Assert.Null(QrAndUrlDetector.ExtractFirstSafeHttpUrl("https://evil.example/\u0007path"));
        Assert.Null(QrAndUrlDetector.ExtractFirstSafeHttpUrl("   "));

        var prev = QrAndUrlDetector.CustomQrDecoder;
        try
        {
            QrAndUrlDetector.CustomQrDecoder = new StubQrDecoder("Scan: https://magictray.example/qr!");
            using var bmp = new Bitmap(8, 8);
            var decoded = QrAndUrlDetector.TryDecodeQr(bmp);
            Assert.NotNull(decoded);
            Assert.Equal("https://magictray.example/qr", decoded!.SafeHttpUrl);
        }
        finally
        {
            QrAndUrlDetector.CustomQrDecoder = prev;
        }
    }

    [Fact]
    public void CircleToSearch_Hotkeys_RespectTextBoxSelectionAndMultilineEnter()
    {
        Assert.True(CircleToSearchService.ShouldRouteCtrlCToOverlay(txtOcrFocused: false, selectionLength: 0));
        Assert.True(CircleToSearchService.ShouldRouteCtrlCToOverlay(txtOcrFocused: true, selectionLength: 0));
        Assert.False(CircleToSearchService.ShouldRouteCtrlCToOverlay(txtOcrFocused: true, selectionLength: 5));

        Assert.True(CircleToSearchService.ShouldTriggerSearchOnEnter(txtOcrFocused: false, ctrlDown: false));
        Assert.False(CircleToSearchService.ShouldTriggerSearchOnEnter(txtOcrFocused: true, ctrlDown: false));
        Assert.True(CircleToSearchService.ShouldTriggerSearchOnEnter(txtOcrFocused: true, ctrlDown: true));
    }

    private sealed class StubQrDecoder(string payload) : IQrPayloadDecoder
    {
        public string? TryDecode(Bitmap bitmap) => payload;
    }
}
