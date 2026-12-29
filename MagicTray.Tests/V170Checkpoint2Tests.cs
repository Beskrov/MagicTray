// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Drawing;
using System.Windows.Forms;
using Xunit;

namespace MagicTray.Tests;

public class V170Checkpoint2Tests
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
    public void DisplayColorToneController_KelvinMultipliersAndComposedRamp_AreValidAndMonotonic()
    {
        var std = DisplayColorToneController.ComputeKelvinMultipliers(6500);
        Assert.Equal(1.0, std.R, 3);
        Assert.Equal(1.0, std.G, 3);
        Assert.Equal(1.0, std.B, 3);

        var warm = DisplayColorToneController.ComputeKelvinMultipliers(5500);
        Assert.True(warm.R > warm.B);
        Assert.InRange(warm.B, 0.5, 0.99);

        var cool = DisplayColorToneController.ComputeKelvinMultipliers(7500);
        Assert.True(cool.B > cool.R);
        Assert.InRange(cool.R, 0.5, 0.99);

        // Combined ShadowBoost + Warm Kelvin ramp stays monotonic in each channel.
        ushort[] ramp = DisplayShadowBoostController.BuildRamp(ShadowBoostLevel.Soft, 5500);
        Assert.Equal(768, ramp.Length);
        for (int ch = 0; ch < 3; ch++)
        {
            int offset = ch * 256;
            for (int i = 1; i < 256; i++)
                Assert.True(ramp[offset + i] >= ramp[offset + i - 1]);
        }
        Assert.True(ramp[255] > ramp[512 + 255]); // R whitepoint > B whitepoint at 5500 K
    }

    [Fact]
    public void DisplayColorToneController_AutoTone_SupportsTrueCctAndLuxFallback()
    {
        // D65 chromaticity (0.3127, 0.3290) ~= 6500 K.
        int? d65 = DisplayColorToneController.ComputeCctFromChromaticity(0.3127f, 0.3290f);
        Assert.NotNull(d65);
        Assert.InRange(d65!.Value, 6300, 6700);

        // True Kelvin sensor takes precedence.
        var trueReading = new AmbientLightReading(true, true, 120f, "TrueColor ALS", ColorTempKelvin: 4500f);
        var (trueTarget, usedTrue) = DisplayColorToneController.ComputeAutoToneKelvin(trueReading);
        Assert.True(usedTrue);
        Assert.InRange(trueTarget, 5200, 6000);

        // Lux-only sensor (like HONOR DRA-XX): dark -> warmer, bright -> 6500 K.
        var darkReading = new AmbientLightReading(true, true, 5f, "ALS Lux");
        var brightReading = new AmbientLightReading(true, true, 600f, "ALS Lux");
        var (darkK, usedDark) = DisplayColorToneController.ComputeAutoToneKelvin(darkReading);
        var (brightK, usedBright) = DisplayColorToneController.ComputeAutoToneKelvin(brightReading);
        Assert.False(usedDark);
        Assert.False(usedBright);
        Assert.Equal(5400, darkK);
        Assert.Equal(6500, brightK);
    }

    [Fact]
    public void AudioDeviceWatcher_MatchesBluetoothDevicesAcrossRegeneratedIds()
    {
        Assert.Equal("freebuds pro", AudioDeviceWatcherService.NormalizeEndpointName("  FreeBuds Pro (2)  "));
        Assert.Equal("headset (jabra evolve)", AudioDeviceWatcherService.NormalizeEndpointName("Headset (Jabra Evolve) (3)"));

        var outputs = new AudioOutputEndpoint[]
        {
            new("{new-guid}", "FreeBuds Pro (2)", AudioEndpointKind.Bluetooth),
            new("{spk-guid}", "Speakers (Realtek)", AudioEndpointKind.Speakers)
        };
        var matchedOut = AudioDeviceWatcherService.FindMatchingOutput(outputs, "{old-guid}", "FreeBuds Pro");
        Assert.NotNull(matchedOut);
        Assert.Equal("{new-guid}", matchedOut!.Id);

        var inputs = new AudioInputEndpoint[]
        {
            new("{new-mic-guid}", "FreeBuds Pro (2)", false)
        };
        var matchedIn = AudioDeviceWatcherService.FindMatchingInput(inputs, "{old-mic-guid}", "FreeBuds Pro");
        Assert.NotNull(matchedIn);
        Assert.Equal("{new-mic-guid}", matchedIn!.Id);

        // Revision guard increments cleanly without invoking COM.
        using var watcher = new AudioDeviceWatcherService();
        long r0 = watcher.RoleRevision;
        watcher.NotifyCallbackReceived();
        watcher.NotifyCallbackReceived();
        Assert.True(watcher.RoleRevision >= r0 + 2);
        Assert.True(CoreAudio.IsComSuccess(0));
        Assert.True(CoreAudio.IsComSuccess(1)); // S_FALSE
        Assert.False(CoreAudio.IsComSuccess(unchecked((int)0x80004005)));
    }

    [Fact]
    public void MeetingModeService_SnapshotAndRestoreActions_AreSymmetric()
    {
        var snap = MeetingModeService.CaptureSnapshot(
            prevOutId: "spk-1",
            prevOutName: "Speakers",
            prevInId: "mic-1",
            prevInName: "Internal Mic",
            prevProfileSlot: 0,
            applyQuietProfile: true,
            prevToastsEnabled: 1,
            enableDnd: true);

        var restore = MeetingModeService.ComputeRestoreActions(snap);
        Assert.True(restore.SwitchOutput);
        Assert.True(restore.SwitchInput);
        Assert.True(restore.RestoreQuietProfile);
        Assert.True(restore.RestoreDnd);

        var minimalSnap = MeetingModeService.CaptureSnapshot(
            prevOutId: null,
            prevOutName: null,
            prevInId: null,
            prevInName: null,
            prevProfileSlot: -1,
            applyQuietProfile: false,
            prevToastsEnabled: null,
            enableDnd: false);
        var minRestore = MeetingModeService.ComputeRestoreActions(minimalSnap);
        Assert.False(minRestore.SwitchOutput);
        Assert.False(minRestore.SwitchInput);
        Assert.False(minRestore.RestoreQuietProfile);
        Assert.False(minRestore.RestoreDnd);
    }

    [Fact]
    public void BluetoothBatteryService_DeduplicatesAndThrottlesLowBatteryAlerts()
    {
        var raw = new BluetoothBatteryDevice[]
        {
            new(@"BTHENUM\DEV_A\12345", "FreeBuds Pro", 18),
            new(@"BTHENUM\DEV_A\12345_DUP", "FreeBuds Pro (2)", 18),
            new(@"BTHLE\DEV_B", "ZeroInvalid", 0),
            new(@"BTHLE\DEV_C", "MX Master", 82)
        };
        var deduped = BluetoothBatteryService.DeduplicateDevices(raw);
        Assert.Equal(2, deduped.Count);
        Assert.Equal("FreeBuds Pro", deduped[0].Name);
        Assert.Equal("MX Master", deduped[1].Name);

        var last = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        var alerted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var t0 = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);

        Assert.True(BluetoothBatteryService.ShouldEmitLowBatteryAlert("FreeBuds Pro", 18, t0, last, alerted));
        // Cooldown prevents spam within 60 minutes.
        Assert.False(BluetoothBatteryService.ShouldEmitLowBatteryAlert("FreeBuds Pro", 17, t0.AddMinutes(10), last, alerted));
        // After 60 minutes cooldown expires -> alerts again.
        Assert.True(BluetoothBatteryService.ShouldEmitLowBatteryAlert("FreeBuds Pro", 15, t0.AddMinutes(61), last, alerted));
        // Recharging >= 25% re-arms immediately.
        Assert.False(BluetoothBatteryService.ShouldEmitLowBatteryAlert("FreeBuds Pro", 30, t0.AddMinutes(62), last, alerted));
        Assert.True(BluetoothBatteryService.ShouldEmitLowBatteryAlert("FreeBuds Pro", 19, t0.AddMinutes(63), last, alerted));
        // 0% readings are ignored.
        Assert.False(BluetoothBatteryService.ShouldEmitLowBatteryAlert("Ghost", 0, t0, last, alerted));
    }

    [Fact]
    public void BluetoothBatteryService_FiltersConnectionStateCleansNamesAndClassifiesKinds()
    {
        Assert.True(BluetoothBatteryService.EvaluateConnectionState(selfConnected: true, btParentConnected: false));
        Assert.False(BluetoothBatteryService.EvaluateConnectionState(selfConnected: false, btParentConnected: true));
        Assert.True(BluetoothBatteryService.EvaluateConnectionState(selfConnected: null, btParentConnected: true));
        Assert.False(BluetoothBatteryService.EvaluateConnectionState(selfConnected: null, btParentConnected: false));
        Assert.False(BluetoothBatteryService.EvaluateConnectionState(selfConnected: null, btParentConnected: null));

        Assert.Equal("Buds4 Pro", BluetoothBatteryService.CleanDisplayName("Buds4 Pro Hands-Free AG"));
        Assert.Equal("FreeBuds Pro", BluetoothBatteryService.CleanDisplayName("FreeBuds Pro Hands-Free AG Audio"));
        Assert.Equal("WH-1000XM5", BluetoothBatteryService.CleanDisplayName("WH-1000XM5 - Avrcp Transport"));
        Assert.Equal("MX Master 3S", BluetoothBatteryService.CleanDisplayName("MX Master 3S"));

        Assert.Equal(
            BluetoothDeviceKind.Headphones,
            BluetoothBatteryService.ClassifyDeviceKind(
                @"BTHENUM\{0000111e-0000-1000-8000-00805f9b34fb}_VID&00010075\1",
                "Unknown Device"));
        Assert.Equal(
            BluetoothDeviceKind.Mouse,
            BluetoothBatteryService.ClassifyDeviceKind(@"BTHLE\DEV_1", "MX Master 3S"));
        Assert.Equal(
            BluetoothDeviceKind.Keyboard,
            BluetoothBatteryService.ClassifyDeviceKind(@"BTHLE\DEV_2", "Keychron K3"));
        Assert.Equal(
            BluetoothDeviceKind.Gamepad,
            BluetoothBatteryService.ClassifyDeviceKind(@"BTHENUM\DEV_3", "Xbox Wireless Controller"));
        Assert.Equal(
            BluetoothDeviceKind.Mouse,
            BluetoothBatteryService.ClassifyDeviceKind(@"BTHLE\DEV_4", "My Pointer", pnpClass: "Mouse"));
        Assert.Equal(
            BluetoothDeviceKind.Generic,
            BluetoothBatteryService.ClassifyDeviceKind(@"BTHLE\DEV_5", "Sensor Tag"));

        var deduped = BluetoothBatteryService.DeduplicateDevices([
            new(@"BTHLE\LONG_ID_1", "Buds4 Pro Hands-Free AG", 76, BluetoothDeviceKind.Headphones),
            new(@"BTHLE\S1", "Buds4 Pro", 76, BluetoothDeviceKind.Generic)
        ]);
        var only = Assert.Single(deduped);
        Assert.Equal("Buds4 Pro", only.Name);
        Assert.Equal(BluetoothDeviceKind.Headphones, only.Kind);
    }

    [Fact]
    public void PrivacyAccessHistoryService_FormatsPackagedAndNonPackagedEntries()
    {
        string exeName = PrivacyAccessHistoryService.FormatAppDisplayName(
            @"C:#Users#User#AppData#Local#Discord#app.exe",
            isNonPackaged: true,
            out string? exePath);
        Assert.Equal("app", exeName);
        Assert.Equal(@"C:\Users\User\AppData\Local\Discord\app.exe", exePath);

        string uwpName = PrivacyAccessHistoryService.FormatAppDisplayName(
            "Microsoft.WindowsCamera_8wekyb3d8bbwe",
            isNonPackaged: false,
            out string? uwpPath);
        Assert.Equal("WindowsCamera", uwpName);
        Assert.Null(uwpPath);

        long nowFt = DateTime.UtcNow.ToFileTimeUtc();
        var active = PrivacyAccessHistoryService.ParseConsentStoreEntry(
            "Microsoft.WindowsCamera_8wekyb3d8bbwe", isNonPackaged: false, nowFt, 0, PrivacyResourceKind.Camera);
        Assert.True(active.IsCurrentlyActive);
        Assert.NotNull(active.LastUsedStartLocal);

        var finished = PrivacyAccessHistoryService.ParseConsentStoreEntry(
            @"C:#Tools#zoom.exe", isNonPackaged: true, nowFt - 10_000_000, nowFt, PrivacyResourceKind.Microphone);
        Assert.False(finished.IsCurrentlyActive);
        Assert.NotNull(finished.LastUsedStopLocal);
    }

    [Fact]
    public void MicMuteIndicatorOverlay_RendersCleanlyAtMultipleStates()
    {
        RunOnSta(() =>
        {
            using var pill = (MicMuteIndicatorOverlay)MicMuteIndicatorOverlay.CreateForLayoutTest();
            using (var bmpMuted = new Bitmap(pill.Width, pill.Height))
                pill.DrawToBitmap(bmpMuted, new Rectangle(Point.Empty, pill.Size));
            pill.UpdateState(muted: false, opacityPercent: 75);
            using (var bmpLive = new Bitmap(pill.Width, pill.Height))
                pill.DrawToBitmap(bmpLive, new Rectangle(Point.Empty, pill.Size));
        });
    }

    [Fact]
    public void AtomicFileWriter_DeleteWithBackup_PreventsBakResurrection()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"mt_delbak_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "baseline.json");
            AtomicFileWriter.WriteAllTextAtomic(file, "{\"v\":1}");
            AtomicFileWriter.WriteAllTextAtomic(file, "{\"v\":2}");
            Assert.True(File.Exists(file));
            Assert.True(File.Exists(AtomicFileWriter.GetBackupPath(file)));

            AtomicFileWriter.DeleteWithBackup(file);
            Assert.False(File.Exists(file));
            Assert.False(File.Exists(AtomicFileWriter.GetBackupPath(file)));
            Assert.Null(AtomicFileWriter.ReadAllTextWithBackupFallback(file));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void AutoBatterySaver_ManualOnAc_AndWakeOnAcReconciliation()
    {
        // Round-trip ManualOnAc = true and backward-compatible parse without manac.
        var manualSnap = new HardwareSettings.AutoBatteryRestoreSnapshot(
            false, 165, GpuController.IntegratedGpuPowerMode.Balanced, false, null, -1, 0, -1, ManualOnAc: true);
        Assert.True(manualSnap.HasAnyPending);
        string raw = HardwareSettings.SerializeAutoBatteryRestore(manualSnap);
        Assert.Contains("manac=1", raw);
        var parsed = HardwareSettings.ParseAutoBatteryRestore(raw);
        Assert.True(parsed.ManualOnAc);
        Assert.Equal(165, parsed.PreviousRefreshHz);

        var legacy = HardwareSettings.ParseAutoBatteryRestore("dgpu=0;hz=165;igpu=1;drr=0;als=0;bright=-1");
        Assert.False(legacy.ManualOnAc);

        // Waking on AC after sleeping on battery (ManualOnAc=false) MUST restore AC settings.
        Assert.Equal(
            MagicTrayContext.PowerReconciliationAction.RestoreAcSettings,
            MagicTrayContext.DecidePowerReconciliation(
                onAc: true,
                autoPowerEnabled: true,
                hasPendingAutoAcRestore: true,
                hasBatteryScenarioTrigger: false,
                hasAcScenarioTrigger: false,
                isShiftSafeStartup: false,
                isActiveConsoleSession: true,
                manualBatterySaverOnAc: false));

        // Explicit manual saver enabled while on AC must NOT be auto-undone.
        Assert.Equal(
            MagicTrayContext.PowerReconciliationAction.None,
            MagicTrayContext.DecidePowerReconciliation(
                onAc: true,
                autoPowerEnabled: true,
                hasPendingAutoAcRestore: true,
                hasBatteryScenarioTrigger: false,
                hasAcScenarioTrigger: false,
                isShiftSafeStartup: false,
                isActiveConsoleSession: true,
                manualBatterySaverOnAc: true));

        // Green tray icon shows on battery saver OR manual saver on AC; cyan when inactive.
        Assert.Equal(TrayIconPowerVisualState.Quiet, MagicTrayContext.ResolveTrayIconPowerState(false, false, onAc: false, batterySaverActive: true));
        Assert.Equal(TrayIconPowerVisualState.Quiet, MagicTrayContext.ResolveTrayIconPowerState(false, false, onAc: true, batterySaverActive: true, manualBatterySaverOnAc: true));
        Assert.Equal(TrayIconPowerVisualState.Smart, MagicTrayContext.ResolveTrayIconPowerState(false, false, onAc: true, batterySaverActive: false));

        Assert.Equal(TrayMiddleClickAction.ToggleBatterySaver, HardwareSettings.ParseTrayMiddleClickAction("ToggleBatterySaver"));
    }
}
