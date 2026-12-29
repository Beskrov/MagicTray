// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Drawing;
using System.Windows.Forms;
using Xunit;

namespace MagicTray.Tests;

public class V170Checkpoint1Tests
{
    private static void RunOnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null)
            throw new AggregateException(failure);
    }

    [Fact]
    public void SystemProfileService_TryResolveSameBootActiveSlot_HonorsBootBoundaryAndRange()
    {
        var sameBoot = new SystemProfileService.SessionBaseline
        {
            BootMinuteUtc = 100_000,
            ActiveSlot = 2
        };
        Assert.True(SystemProfileService.TryResolveSameBootActiveSlot(sameBoot, 100_001, 5, out int restored));
        Assert.Equal(2, restored);

        // After reboot (difference >= 2 min), baseline must NOT restore ActiveSlot.
        Assert.False(SystemProfileService.TryResolveSameBootActiveSlot(sameBoot, 100_005, 5, out int afterReboot));
        Assert.Equal(-1, afterReboot);

        // Invalid or empty slot indices are rejected safely.
        var badSlot = new SystemProfileService.SessionBaseline { BootMinuteUtc = 100_000, ActiveSlot = 9 };
        Assert.False(SystemProfileService.TryResolveSameBootActiveSlot(badSlot, 100_000, 5, out _));
        Assert.False(SystemProfileService.TryResolveSameBootActiveSlot(null, 100_000, 5, out _));
    }

    [Fact]
    public void MagicTrayContext_ShouldReapplyLinkedBatteryProfileAfterReboot_TruthTable()
    {
        // Rebooted on battery with saved battery restore snapshot and ActiveSlot=-1 -> reapply quietly.
        Assert.True(MagicTrayContext.ShouldReapplyLinkedBatteryProfileAfterReboot(
            onAc: false,
            autoPowerEnabled: true,
            hasPendingAutoAcRestore: true,
            hasBatteryScenarioTrigger: false,
            appliedBatteryProfileSlot: 0,
            currentActiveProfileSlot: -1));

        // Same boot where profile is already active -> do nothing.
        Assert.False(MagicTrayContext.ShouldReapplyLinkedBatteryProfileAfterReboot(
            onAc: false,
            autoPowerEnabled: true,
            hasPendingAutoAcRestore: true,
            hasBatteryScenarioTrigger: false,
            appliedBatteryProfileSlot: 0,
            currentActiveProfileSlot: 0));

        // User manually switched to another profile (e.g. Quiet=1) -> NEVER overwrite it!
        Assert.False(MagicTrayContext.ShouldReapplyLinkedBatteryProfileAfterReboot(
            onAc: false,
            autoPowerEnabled: true,
            hasPendingAutoAcRestore: true,
            hasBatteryScenarioTrigger: false,
            appliedBatteryProfileSlot: 0,
            currentActiveProfileSlot: 1));

        // On AC or when scenario trigger owns battery transition -> do not reapply.
        Assert.False(MagicTrayContext.ShouldReapplyLinkedBatteryProfileAfterReboot(
            onAc: true,
            autoPowerEnabled: true,
            hasPendingAutoAcRestore: true,
            hasBatteryScenarioTrigger: false,
            appliedBatteryProfileSlot: 0,
            currentActiveProfileSlot: -1));
        Assert.False(MagicTrayContext.ShouldReapplyLinkedBatteryProfileAfterReboot(
            onAc: false,
            autoPowerEnabled: true,
            hasPendingAutoAcRestore: true,
            hasBatteryScenarioTrigger: true,
            appliedBatteryProfileSlot: 0,
            currentActiveProfileSlot: -1));
        Assert.False(MagicTrayContext.ShouldReapplyLinkedBatteryProfileAfterReboot(
            onAc: false,
            autoPowerEnabled: true,
            hasPendingAutoAcRestore: true,
            hasBatteryScenarioTrigger: false,
            appliedBatteryProfileSlot: null,
            currentActiveProfileSlot: -1));
    }

    [Fact]
    public void AdminBadgePainter_RefreshAttachedShields_UpdatesLiveButtonsWithoutRecreating()
    {
        RunOnSta(() =>
        {
            var prev = AdminBadgePainter.ShouldShowOverrideForTest;
            try
            {
                bool show = false;
                AdminBadgePainter.ShouldShowOverrideForTest = () => show;

                using var form = new Form();
                using var btn = new Button { Text = "Test", Width = 100, Height = 32 };
                form.Controls.Add(btn);
                _ = form.Handle;
                _ = btn.Handle;

                AdminBadgePainter.AttachCornerShield(btn);
                using (var bmpOff = new Bitmap(btn.Width, btn.Height))
                    btn.DrawToBitmap(bmpOff, new Rectangle(Point.Empty, btn.Size));

                show = true;
                AdminBadgePainter.RefreshAttachedShields();
                using (var bmpOn = new Bitmap(btn.Width, btn.Height))
                    btn.DrawToBitmap(bmpOn, new Rectangle(Point.Empty, btn.Size));

                show = false;
                AdminBadgePainter.RefreshAttachedShields();
            }
            finally
            {
                AdminBadgePainter.ShouldShowOverrideForTest = prev;
            }
        });
    }

    [Fact]
    public void AppearanceSettingsDialog_IsNotTopMost_AndGuardsDeactivateClose()
    {
        RunOnSta(() =>
        {
            using var dlg = AppearanceSettingsDialog.BuildDialogForTest();
            Assert.False(dlg.TopMost);

            Assert.False(AppearanceSettingsDialog.ShouldCloseOnDeactivate(childDialogOpen: true, anyDropdownOpen: false, openedTickMs: 100, nowTickMs: 1000));
            Assert.False(AppearanceSettingsDialog.ShouldCloseOnDeactivate(childDialogOpen: false, anyDropdownOpen: true, openedTickMs: 100, nowTickMs: 1000));
            Assert.False(AppearanceSettingsDialog.ShouldCloseOnDeactivate(childDialogOpen: false, anyDropdownOpen: false, openedTickMs: 100, nowTickMs: 180));
            Assert.True(AppearanceSettingsDialog.ShouldCloseOnDeactivate(childDialogOpen: false, anyDropdownOpen: false, openedTickMs: 100, nowTickMs: 400));
        });
    }

    [Fact]
    public void HardwareSettings_ParseTrayWheelAction_DefaultsOffAndMapsValidValues()
    {
        Assert.Equal(TrayWheelAction.Off, HardwareSettings.ParseTrayWheelAction(null));
        Assert.Equal(TrayWheelAction.Off, HardwareSettings.ParseTrayWheelAction(""));
        Assert.Equal(TrayWheelAction.Off, HardwareSettings.ParseTrayWheelAction("unknown"));
        Assert.Equal(TrayWheelAction.Brightness, HardwareSettings.ParseTrayWheelAction("brightness"));
        Assert.Equal(TrayWheelAction.Volume, HardwareSettings.ParseTrayWheelAction("2"));
        Assert.Equal(TrayWheelAction.ReminderTimer, HardwareSettings.ParseTrayWheelAction("ReminderTimer"));
    }

    [Fact]
    public void ToastPopup_ComputeQuickDurationMs_ScalesSmoothlyAcrossLanguages()
    {
        int sShort = ToastPopup.ComputeQuickDurationMs("Экран: 165 Гц");
        int s60 = ToastPopup.ComputeQuickDurationMs(new string('a', 60));
        int s100 = ToastPopup.ComputeQuickDurationMs(new string('a', 100));
        int s150 = ToastPopup.ComputeQuickDurationMs(new string('a', 150));
        int s200 = ToastPopup.ComputeQuickDurationMs(new string('a', 200));
        int s300 = ToastPopup.ComputeQuickDurationMs(new string('a', 300));

        Assert.Equal(1700, sShort);
        Assert.True(s60 > sShort);
        Assert.True(s100 > s60);
        Assert.True(s150 > s100);
        Assert.True(s200 > s150);
        Assert.True(s300 >= s200);

        // 25 Chinese characters convey roughly a full sentence and should get extra reading time.
        string zhSentence = "这是一条较长的中文提示信息用于测试阅读时间延长效果";
        Assert.True(ToastPopup.ComputeQuickDurationMs(zhSentence) > ToastPopup.DefaultQuickDurationMs);
    }

    [Fact]
    public void ReminderTimerService_StepScale_Rounding_HardStops_AndLifecycle()
    {
        // Exact upward sequence.
        int[] expected = [0, 1, 2, 3, 5, 10, 15, 20, 30, 45, 60, 90, 120, 180, 240, 360];
        Assert.Equal(expected, ReminderTimerService.StepMinutes);

        int cur = 0;
        for (int i = 1; i < expected.Length; i++)
        {
            cur = ReminderTimerService.ResolveNextStepMinutes(null, true, cur, +1);
            Assert.Equal(expected[i], cur);
        }
        // Hard stop at 6 h (no wrap-around).
        Assert.Equal(360, ReminderTimerService.ResolveNextStepMinutes(null, true, 360, +1));

        // Hard stop at Off (no wrap-around).
        Assert.Equal(0, ReminderTimerService.ResolveNextStepMinutes(null, true, 0, -1));

        // Mid-countdown rounding: 42 min left -> up = 45, down = 30.
        Assert.Equal(45, ReminderTimerService.ResolveNextStepMinutes(TimeSpan.FromMinutes(42), false, 0, +1));
        Assert.Equal(30, ReminderTimerService.ResolveNextStepMinutes(TimeSpan.FromMinutes(42), false, 0, -1));

        // Countdown format checks.
        Assert.Equal("14:32", ReminderTimerService.FormatRemainingCountdown(TimeSpan.FromSeconds(14 * 60 + 32)));
        Assert.Equal("1:05:00", ReminderTimerService.FormatRemainingCountdown(TimeSpan.FromSeconds(3900)));

        // Lifecycle with fake clock: commit -> tick before expiry -> tick at expiry plays chime & toast.
        RunOnSta(() =>
        {
            DateTime now = new(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);
            int chimes = 0;
            var toasts = new List<(string Text, int DurationMs)>();
            using var svc = new ReminderTimerService(
                showToast: (text, ms) => toasts.Add((text, ms)),
                utcNow: () => now,
                playChime: () => chimes++);

            svc.AdjustByWheelStep(+1); // 1 min pending
            Assert.True(svc.HasPendingCommit);
            Assert.Equal(1, svc.PendingMinutes);
            Assert.False(svc.IsActive);

            svc.CommitPending();
            Assert.True(svc.IsActive);
            Assert.Equal(1, svc.SelectedMinutes);
            Assert.NotNull(svc.FormatRemainingForTray());

            now = now.AddSeconds(30);
            svc.CheckTick();
            Assert.True(svc.IsActive);
            Assert.Equal(0, chimes);

            now = now.AddSeconds(31);
            svc.CheckTick();
            Assert.False(svc.IsActive);
            Assert.Null(svc.FormatRemainingForTray());
            Assert.Equal(1, chimes);
            Assert.Equal(ReminderTimerService.ExpirationToastDurationMs, toasts[^1].DurationMs);
        });
    }

    [Fact]
    public void TrayWheelHookService_ConsumeWheelSteps_HandlesHighResSubDetents()
    {
        int acc = 0;
        Assert.Equal(0, TrayWheelHookService.ConsumeWheelSteps(ref acc, 40));
        Assert.Equal(0, TrayWheelHookService.ConsumeWheelSteps(ref acc, 40));
        Assert.Equal(1, TrayWheelHookService.ConsumeWheelSteps(ref acc, 40));
        Assert.Equal(0, acc);
        Assert.Equal(-1, TrayWheelHookService.ConsumeWheelSteps(ref acc, -120));
    }

    [Fact]
    public void TrayHoverCardPopup_ShowsTimerRowsOnlyWhenActive()
    {
        RunOnSta(() =>
        {
            using var inactiveCard = TrayHoverCardPopup.CreateForLayoutTest(withActiveTimers: false);
            int hInactive = inactiveCard.PreferredSize.Height;

            using var activeCard = TrayHoverCardPopup.CreateForLayoutTest(withActiveTimers: true);
            int hActive = activeCard.PreferredSize.Height;

            Assert.True(hActive > hInactive);
        });
    }

    [Fact]
    public void ShellTrayIcon_AddIconConfig_SetsNonEmptyMagicTrayTip()
    {
        var (flags, tip) = ShellTrayIcon.GetAddIconTooltipConfig(hasIcon: true);
        Assert.True((flags & 0x00000004u) != 0);
        Assert.Equal("MagicTray", tip);
    }

    [Fact]
    public void TrayHoverCardPopup_ComputePopupLocation_LeavesClearanceAboveTaskbarTooltip()
    {
        var workArea = new Rectangle(0, 0, 1920, 1032);
        var popupSize = new Size(260, 140);
        var cursorPos = new Point(1700, 1055);

        foreach (float dpiScale in new[] { 1.0f, 1.5f })
        {
            var loc = TrayHoverCardPopup.ComputePopupLocation(workArea, popupSize, cursorPos, dpiScale);
            int expectedMinClearance = (int)Math.Round(42f * dpiScale);
            Assert.True(workArea.Bottom - (loc.Y + popupSize.Height) >= expectedMinClearance);
        }
    }
}
