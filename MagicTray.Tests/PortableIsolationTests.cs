// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using Microsoft.Win32;
using Xunit;

namespace MagicTray.Tests;

public sealed class PortableIsolationTests
{
    private static string CreateTempDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void AppSettingsStore_PortableMode_IsolatesAllReadsWritesAndDeletesWithoutRegistryAccess()
    {
        string tempDir = CreateTempDir("mt_portable_store");
        string settingsPath = Path.Combine(tempDir, "Data", AppSettingsStore.PortableSettingsFileName);
        int regAccessCount = 0;

        try
        {
            AppSettingsStore.OnRegistryAccessForTest = () => Interlocked.Increment(ref regAccessCount);
            using (AppSettingsStore.UsePortableScopeForTest(settingsPath, isPortable: true))
            {
                AppSettingsStore.SetString("StrKey", "hello");
                AppSettingsStore.SetInt("IntKey", 42);
                AppSettingsStore.SetBool("BoolKey", true);
                AppSettingsStore.SetLong("LongKey", 9876543210L);
                AppSettingsStore.SetString("TempDelete", "remove-me");
                AppSettingsStore.DeleteValue("TempDelete");

                // Verify core modules route strictly through AppSettingsStore with 0 registry calls.
                HardwareSettings.FirstRunClickHintShown = true;
                var restoreSnap = new HardwareSettings.AutoBatteryRestoreSnapshot(
                    DisabledDgpu: true,
                    PreviousRefreshHz: 120,
                    PreviousIgpuMode: null,
                    EnabledDrr: false,
                    PreviousAdaptiveBrightness: null,
                    PreviousBrightness: -1,
                    AppliedBatteryProfileSlot: null,
                    PreviousProfileSlot: null,
                    ManualOnAc: false,
                    PausedRemoteWork: false);
                HardwareSettings.AutoBatteryRestore = restoreSnap;
                TrayMenuVisibility.SaveLayout(new Dictionary<string, TrayMenuPlacement>
                {
                    ["perf_profiles"] = TrayMenuPlacement.Main,
                    ["dgpu"] = TrayMenuPlacement.Extra
                });
                SystemProfileService.ScenariosEnabled = true;
                HubDialogs.IsCompactMode = true;
                ThemePalette.ResetModeCacheForTest();
                ThemePalette.Mode = AppThemeMode.Dark;
                GpuController.AutoPowerModeEnabled = true;
                GpuController.IgpuPowerMode = GpuController.IntegratedGpuPowerMode.MaxBattery;

                Assert.True(File.Exists(settingsPath));
                Assert.Equal(0, regAccessCount);

                // Reload from disk and verify persistence.
                AppSettingsStore.ReloadPortableForTest();
                ThemePalette.ResetModeCacheForTest();

                Assert.Equal("hello", AppSettingsStore.GetString("StrKey"));
                Assert.Equal(42, AppSettingsStore.GetInt("IntKey"));
                Assert.True(AppSettingsStore.GetBool("BoolKey", false));
                Assert.Equal(9876543210L, AppSettingsStore.GetValue("LongKey"));
                Assert.False(AppSettingsStore.HasValue("TempDelete"));

                Assert.True(HardwareSettings.FirstRunClickHintShown);
                Assert.True(HardwareSettings.AutoBatteryRestore.DisabledDgpu);
                Assert.Equal(120, HardwareSettings.AutoBatteryRestore.PreviousRefreshHz);
                Assert.Equal(TrayMenuPlacement.Main, TrayMenuVisibility.LoadLayout()["perf_profiles"]);
                Assert.Equal(TrayMenuPlacement.Extra, TrayMenuVisibility.LoadLayout()["dgpu"]);
                Assert.True(SystemProfileService.ScenariosEnabled);
                Assert.True(HubDialogs.IsCompactMode);
                Assert.Equal(AppThemeMode.Dark, ThemePalette.Mode);
                Assert.True(GpuController.AutoPowerModeEnabled);
                Assert.Equal(GpuController.IntegratedGpuPowerMode.MaxBattery, GpuController.IgpuPowerMode);
                Assert.Equal(0, regAccessCount);
            }
        }
        finally
        {
            AppSettingsStore.OnRegistryAccessForTest = null;
            ThemePalette.ResetModeCacheForTest();
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AppSettingsStore_PortableReadOnlyFile_KeepsChangesInMemoryWithoutThrowing()
    {
        string tempDir = CreateTempDir("mt_portable_ro");
        string settingsPath = Path.Combine(tempDir, "Data", AppSettingsStore.PortableSettingsFileName);
        int regAccessCount = 0;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
            File.WriteAllText(settingsPath, AppSettingsStore.SerializePortableDocument(new PortableSettingsDocument
            {
                FormatVersion = 1,
                OfferCheckupOnPortableStart = true,
                Values = new Dictionary<string, PortableSettingEntry>(StringComparer.OrdinalIgnoreCase)
                {
                    ["ThemeMode"] = new() { Kind = nameof(RegistryValueKind.DWord), Value = "1" }
                }
            }));
            File.SetAttributes(settingsPath, FileAttributes.ReadOnly);

            AppSettingsStore.OnRegistryAccessForTest = () => Interlocked.Increment(ref regAccessCount);
            using (AppSettingsStore.UsePortableScopeForTest(settingsPath, isPortable: true))
            {
                Assert.Equal(1, AppSettingsStore.GetInt("ThemeMode"));
                AppSettingsStore.SetInt("ThemeMode", 2);
                AppSettingsStore.SetString("InMemoryOnly", "yes");

                Assert.Equal(2, AppSettingsStore.GetInt("ThemeMode"));
                Assert.Equal("yes", AppSettingsStore.GetString("InMemoryOnly"));
                Assert.Equal(0, regAccessCount);
            }
        }
        finally
        {
            AppSettingsStore.OnRegistryAccessForTest = null;
            if (File.Exists(settingsPath))
                File.SetAttributes(settingsPath, FileAttributes.Normal);
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AppSettingsStore_PortableLegacyConfigFallback_SanitizesAndNeverTouchesRegistry()
    {
        string tempDir = CreateTempDir("mt_portable_legacy");
        string dataDir = Path.Combine(tempDir, "Data");
        string legacyPath = Path.Combine(dataDir, PortableExportService.PortableConfigFileName);
        string settingsPath = Path.Combine(dataDir, AppSettingsStore.PortableSettingsFileName);
        int regAccessCount = 0;

        try
        {
            Directory.CreateDirectory(dataDir);
            var legacyBackup = new SettingsBackupService.SettingsBackupDto
            {
                AppVersion = "1.7.0",
                OfferCheckupOnPortableStart = true,
                RegistryValues = new Dictionary<string, SettingsBackupService.RegistryEntryDto>
                {
                    ["AppLanguageOverride"] = new() { Kind = "String", Value = "English" },
                    ["PowerModeMask"] = new() { Kind = "DWord", Value = "31" },
                    ["ElevatedStartupTaskEnabled"] = new() { Kind = "DWord", Value = "1" },
                    ["FnKey_F12_Exe"] = new() { Kind = "String", Value = @"C:\Secret\app.exe" }
                }
            };
            File.WriteAllText(legacyPath, SettingsBackupService.SerializeBackup(legacyBackup));

            AppSettingsStore.OnRegistryAccessForTest = () => Interlocked.Increment(ref regAccessCount);
            using (AppSettingsStore.UsePortableScopeForTest(settingsPath, isPortable: true))
            {
                AppSettingsStore.EnsurePortableLoaded();
                Assert.Equal("English", AppSettingsStore.GetString("AppLanguageOverride"));
                Assert.False(AppSettingsStore.HasValue("PowerModeMask"));
                Assert.False(AppSettingsStore.HasValue("ElevatedStartupTaskEnabled"));
                Assert.False(AppSettingsStore.HasValue("FnKey_F12_Exe"));
                Assert.True(File.Exists(settingsPath));
                Assert.Equal(0, regAccessCount);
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
    public void PortableExport_WritesPortableSettingsJson_WithOfferFlagAndZeroLeaks()
    {
        string tempDir = CreateTempDir("mt_portable_export_new");
        string fakeExe = Path.Combine(tempDir, "src.exe");
        string usbDir = Path.Combine(tempDir, "usb");
        int regAccessCount = 0;

        try
        {
            File.WriteAllText(fakeExe, "stub");
            var source = new SettingsBackupService.SettingsBackupDto
            {
                AppVersion = "1.7.0",
                CustomHotkeysJson = "[{\"ExePath\":\"C:\\\\Secret\\\\tool.exe\"}]",
                RegistryValues = new Dictionary<string, SettingsBackupService.RegistryEntryDto>
                {
                    ["AppLanguageOverride"] = new() { Kind = "String", Value = "English" },
                    ["ThemeMode"] = new() { Kind = "DWord", Value = "2" },
                    ["PowerModeMask"] = new() { Kind = "DWord", Value = "31" },
                    ["ManualDgpuDisabled"] = new() { Kind = "DWord", Value = "1" },
                    ["ClipboardHistoryEnabled"] = new() { Kind = "DWord", Value = "1" },
                    ["ElevatedStartupTaskEnabled"] = new() { Kind = "DWord", Value = "1" },
                    ["KeepAwakeAutoProcessList"] = new() { Kind = "String", Value = "blender.exe" }
                }
            };

            var result = PortableExportService.CreatePortableCopy(usbDir, fakeExe, source);
            Assert.EndsWith(AppSettingsStore.PortableSettingsFileName, result.ConfigPath, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(result.ConfigPath));
            Assert.True(PortableExportService.ShouldOfferCheckupOnPortableStart(result.ConfigPath, isPortableOverride: true, dismissedOverride: false));

            string json = File.ReadAllText(result.ConfigPath);
            Assert.Contains("\"OfferCheckupOnPortableStart\": true", json);
            Assert.DoesNotContain("PowerModeMask", json);
            Assert.DoesNotContain("ManualDgpuDisabled", json);
            Assert.DoesNotContain("ClipboardHistoryEnabled", json);
            Assert.DoesNotContain("ElevatedStartupTaskEnabled", json);
            Assert.DoesNotContain("blender.exe", json);

            AppSettingsStore.OnRegistryAccessForTest = () => Interlocked.Increment(ref regAccessCount);
            using (AppSettingsStore.UsePortableScopeForTest(result.ConfigPath, isPortable: true))
            {
                Assert.Equal("English", AppSettingsStore.GetString("AppLanguageOverride"));
                Assert.Equal(2, AppSettingsStore.GetInt("ThemeMode"));
                Assert.False(AppSettingsStore.HasValue("PowerModeMask"));
                Assert.Equal(0, regAccessCount);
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
    public void StartupAndTasks_AreBlockedInPortableMode_AndLocalized()
    {
        Assert.True(StartupManager.IsBlockedByPortableMode(isPortableOverride: true));
        Assert.False(StartupManager.IsBlockedByPortableMode(isPortableOverride: false));
        Assert.False(StartupManager.IsEnabledForMode(isPortableOverride: true));
        Assert.False(StartupManager.TrySetEnabled(true, isPortableOverride: true));
        Assert.False(StartupManager.TrySetEnabled(false, isPortableOverride: true));

        Assert.True(PrivilegedHardware.IsTaskRegistrationBlockedByPortableMode(isPortableOverride: true));
        Assert.False(PrivilegedHardware.IsTaskRegistrationBlockedByPortableMode(isPortableOverride: false));

        var prev = L.OverrideForTests;
        try
        {
            foreach (var lang in new[] { AppLanguage.Russian, AppLanguage.English, AppLanguage.Chinese })
            {
                L.OverrideForTests = lang;
                string msg = StartupManager.PortableStartupBlockedMessage;
                Assert.False(string.IsNullOrWhiteSpace(msg));
                if (lang != AppLanguage.Russian)
                    Assert.DoesNotMatch("[А-Яа-я]", msg);
            }
        }
        finally
        {
            L.OverrideForTests = prev;
        }
    }

    [Fact]
    public void Program_SingleInstanceConflict_PortableNeverKillsExistingInstance()
    {
        Assert.False(Program.ShouldTakeOverSingleInstance(currentIsAdmin: true, otherNonAdminRunning: true, isPortable: true));
        Assert.False(Program.ShouldTakeOverSingleInstance(currentIsAdmin: false, otherNonAdminRunning: true, isPortable: true));
        Assert.True(Program.ShouldTakeOverSingleInstance(currentIsAdmin: true, otherNonAdminRunning: true, isPortable: false));

        Assert.Equal(
            Program.SingleInstanceConflictAction.ShowPortableAlreadyRunningNotice,
            Program.ResolveSingleInstanceConflict(isPortable: true, currentIsAdmin: true, otherNonAdminRunning: true));
        Assert.Equal(
            Program.SingleInstanceConflictAction.ShowPortableAlreadyRunningNotice,
            Program.ResolveSingleInstanceConflict(isPortable: true, currentIsAdmin: false, otherNonAdminRunning: false));
        Assert.Equal(
            Program.SingleInstanceConflictAction.TakeOverElevated,
            Program.ResolveSingleInstanceConflict(isPortable: false, currentIsAdmin: true, otherNonAdminRunning: true));
        Assert.Equal(
            Program.SingleInstanceConflictAction.ActivateExisting,
            Program.ResolveSingleInstanceConflict(isPortable: false, currentIsAdmin: false, otherNonAdminRunning: true));
    }
}
