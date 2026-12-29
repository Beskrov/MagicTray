// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace MagicTray;

/// <summary>
/// Можно ли ради команды показать запрос UAC, если фоновая задача ещё
/// не зарегистрирована или указывает на прежний путь приложения.
/// </summary>
internal enum Elevation
{
    /// <summary>Команда идёт только через задачу: её не инициировал человек.</summary>
    Never,

    /// <summary>
    /// Запрос допустим, пока человек не отклонил его в этом сеансе: иначе
    /// фоновые действия - опрос датчиков при наведении на значок - показывали
    /// бы окно UAC снова и снова.
    /// </summary>
    UnlessDeclined,

    /// <summary>Действие пользователя: спросить можно всегда.</summary>
    Interactive
}

/// <summary>
/// Привилегированный экземпляр выполнил команду, но оборудование её отклонило.
/// Сообщение - то, что записал привилегированный экземпляр.
/// </summary>
internal sealed class PrivilegedCommandException(string message) : InvalidOperationException(message);

internal static class PrivilegedHardware
{
    private const string LegacyTaskName = "MagicTray Privileged Hardware";
    private const char CommandSeparator = '\u001F';
    private const string BacklightStateArgument = "--apply-keyboard-backlight-state";
    private const int PickupTimeoutMilliseconds = 10_000;
    // Задача ограничена по времени; длинные команды с паузой укладываются с запасом.
    private const int ResultTimeoutMilliseconds = 30_000;
    private static readonly object RunLock = new();

    // Persistent across restarts (A3): -1 = not loaded yet, 0 = false, 1 = true.
    private static volatile int _elevationDeclinedCache = -1;

    // Кэшируем проверку регистрации задачи и сбрасываем при сбое запуска.
    private static volatile bool _tasksVerified;
    private static volatile string? _lastMismatchLog;
    private static volatile string? _lastNoResultArgLogged;

    internal static string BuildTaskNameForSid(string? userSid)
    {
        if (string.IsNullOrWhiteSpace(userSid))
            return LegacyTaskName;
        string sanitized = new string(userSid.Trim().Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray());
        return string.IsNullOrWhiteSpace(sanitized)
            ? LegacyTaskName
            : $"{LegacyTaskName} ({sanitized})";
    }

    private static string CurrentTaskName
        => BuildTaskNameForSid(WindowsIdentity.GetCurrent().User?.Value);

    private static dynamic GetCurrentOrLegacyTask(dynamic folder)
    {
        try
        {
            return folder.GetTask(CurrentTaskName);
        }
        catch (Exception ex) when (ex is FileNotFoundException || (ex is COMException com && (uint)com.HResult == 0x80070002))
        {
            return folder.GetTask(LegacyTaskName);
        }
    }

    internal static bool IsTaskRegistrationBlockedByPortableMode(bool? isPortableOverride = null)
        => isPortableOverride ?? AppPaths.IsPortable;

    internal static void EnsureRegistered()
    {
        if (IsTaskRegistrationBlockedByPortableMode())
        {
            AppLog.Info("PrivilegedHardware.EnsureRegistered skipped in portable mode.");
            return;
        }

        string exePath = GetExecutablePath();
        // Strict SEC-30 ACL hard-blocking is deferred to v1.9.0 alongside the Program Files installer.

        dynamic? service = null;
        dynamic? folder = null;
        dynamic? definition = null;
        dynamic? action = null;
        try
        {
            service = CreateService();
            folder = service.GetFolder("\\");
            definition = service.NewTask(0);
            definition.RegistrationInfo.Description = "MagicTray privileged hardware control";
            definition.Principal.UserId = WindowsIdentity.GetCurrent().Name;
            definition.Principal.LogonType = 3;
            definition.Principal.RunLevel = 1;
            definition.Settings.Enabled = true;
            definition.Settings.AllowDemandStart = true;
            definition.Settings.DisallowStartIfOnBatteries = false;
            definition.Settings.StopIfGoingOnBatteries = false;
            definition.Settings.ExecutionTimeLimit = "PT1M";
            definition.Settings.MultipleInstances = 1; // TASK_INSTANCES_QUEUE: не терять параллельные вызовы
            if (HardwareSettings.WmiWorkerEcoQoSOptOut && SafeModePolicy.IsFeatureAllowed(SafeModeFeature.EcoQoSOptOut))
                definition.Settings.Priority = 5; // Normal priority (default 7 = below normal)

            action = definition.Actions.Create(0);
            action.Path = exePath;
            action.Arguments = "--run-pending-hardware-command";
            string taskName = CurrentTaskName;
            folder.RegisterTaskDefinition(taskName, definition, 6, null, null, 3, null);
            if (!string.Equals(taskName, LegacyTaskName, StringComparison.OrdinalIgnoreCase))
                DeleteTask(folder, LegacyTaskName);
            _tasksVerified = true;
        }
        finally
        {
            Release(action);
            Release(definition);
            Release(folder);
            Release(service);
        }
    }

    internal static bool AreTasksAvailableCached()
        => !IsTaskRegistrationBlockedByPortableMode() && _tasksVerified;

    internal static bool AreTasksAvailable()
    {
        if (IsTaskRegistrationBlockedByPortableMode())
            return false;

        if (_tasksVerified)
            return true;

        string exePath = GetExecutablePath();

        dynamic? service = null;
        dynamic? folder = null;
        dynamic? task = null;
        dynamic? definition = null;
        dynamic? action = null;
        try
        {
            service = CreateService();
            folder = service.GetFolder("\\");
            task = GetCurrentOrLegacyTask(folder);
            definition = task.Definition;
            action = definition.Actions.Item(1);
            var executablePath = Convert.ToString(action.Path);
            var taskUserId = Convert.ToString(definition.Principal.UserId);
            var currentIdentity = WindowsIdentity.GetCurrent();
            bool ownerMatches = DoesTaskOwnerMatch(taskUserId, currentIdentity.Name, currentIdentity.User?.Value);
            const string expectedArgs = "--run-pending-hardware-command";
            bool matchesExe = !string.IsNullOrWhiteSpace(executablePath)
                && File.Exists(executablePath)
                && string.Equals(Path.GetFullPath(executablePath), Path.GetFullPath(exePath), StringComparison.OrdinalIgnoreCase)
                && string.Equals(Convert.ToString(action.Arguments)?.Trim(), expectedArgs, StringComparison.Ordinal);
            _tasksVerified = matchesExe && ownerMatches;
            if (!_tasksVerified)
            {
                string mismatchMsg = $"PrivilegedHardware: task verification mismatch (matchesExe={matchesExe}, ownerMatches={ownerMatches}, taskUser='{taskUserId}')";
                if (!string.Equals(_lastMismatchLog, mismatchMsg, StringComparison.Ordinal))
                {
                    _lastMismatchLog = mismatchMsg;
                    AppLog.Info(mismatchMsg);
                }
            }
            else
            {
                _lastMismatchLog = null;
            }
            return _tasksVerified;
        }
        catch (Exception ex)
        {
            if (!IsElevationDeclined())
                AppLog.Info($"PrivilegedHardware: AreTasksAvailable failed: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
        finally
        {
            Release(action);
            Release(definition);
            Release(task);
            Release(folder);
            Release(service);
        }
    }

    internal static void RemoveRegistered()
    {
        if (IsTaskRegistrationBlockedByPortableMode())
            return;

        dynamic? service = null;
        dynamic? folder = null;
        try
        {
            service = CreateService();
            folder = service.GetFolder("\\");
            _tasksVerified = false;
            DeleteTask(folder, CurrentTaskName);
            DeleteTask(folder, LegacyTaskName);
            DeleteTask(folder, "MagicTray Hardware Command");
            DeleteTask(folder, "MagicTray Hardware Settings");
        }
        finally
        {
            Release(folder);
            Release(service);
        }
    }

    internal static bool TryRunGrantBrightnessAccessTask()
        => TryRunTask(Elevation.UnlessDeclined, "--grant-brightness-access", "1");

    internal static bool TryRunStartupBatchTask(string requestId, Elevation elevation = Elevation.UnlessDeclined)
        => TryRunTask(elevation, "--startup-batch", requestId);

    internal static Task<bool> TryRunElevatedStartupTaskAsync(bool enabled, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-elevated-startup", enabled.ToString()));

    internal static bool TryRunCameraTask(bool off)
        => TryRunTask(Elevation.Interactive, "--apply-camera-off", off.ToString());

    internal static Task<bool> TryRunCameraPnpTaskAsync(bool off, Elevation elevation = Elevation.UnlessDeclined)
        => Task.Run(() => TryRunTask(elevation, "--apply-camera-pnp", off.ToString()));

    internal static Task<bool> TryRunTouchpadEnabledTaskAsync(bool enabled, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-touchpad-enabled", enabled.ToString()));

    internal static Task<bool> TryRunTouchscreenDisabledTaskAsync(bool disable, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-touchscreen-disabled", disable.ToString()));

    internal static Task<bool> TryRunVbsHvciTaskAsync(bool enabled, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-vbs-hvci", enabled.ToString()));

    internal static Task<bool> TryRunKvmHibernateTaskAsync(bool preventHibernateOnAc, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-kvm-hibernate", preventHibernateOnAc.ToString()));

    internal static Task<bool> TryRunFanFullSpeedTaskAsync(bool enabled, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-fan-full-speed", enabled.ToString()));

    internal static bool TryRunGrantCameraAccessTask(Elevation elevation)
        => TryRunTask(elevation, "--grant-camera-access", "1");

    internal static Task<bool> TryRunRestoreCameraBiosModelTaskAsync(Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-camera-bios-restore", "1"));

    internal static Task<bool> TryRunSyncCameraBiosSpoofTaskAsync(bool wantOff, Elevation elevation = Elevation.UnlessDeclined)
        => Task.Run(() => TryRunTask(elevation, "--apply-camera-bios-sync", wantOff.ToString()));

    internal static bool TryRunCameraBiosTestTask(string modelOrRestore, Elevation elevation = Elevation.Interactive)
        => TryRunTask(elevation, "--apply-camera-bios-test", modelOrRestore);

    internal static bool TryRunCameraMftChainTask(string mode, Elevation elevation = Elevation.Interactive)
        => TryRunTask(elevation, "--apply-camera-mft-chain", mode);

    internal static Task<bool> TryRunCameraMftChainTaskAsync(string mode, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-camera-mft-chain", mode));

    internal static Task<bool> TryRunBacklightTaskAsync(
        KeyboardBacklightLevel level, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-keyboard-backlight", level.ToString()));

    internal static Task<bool> TryRunBacklightTimeoutTaskAsync(
        ushort seconds, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-keyboard-backlight-timeout", seconds.ToString()));

    internal static Task<bool> TryRunBacklightStateTaskAsync(
        KeyboardBacklightLevel level, ushort seconds, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, BacklightStateArgument, $"{level},{seconds}"));

    internal static Task<bool> TryRunBatteryTaskAsync(BatteryProtectionMode mode)
        => Task.Run(() => TryRunTask(Elevation.Interactive, "--apply-battery-mode", mode.ToString()));

    internal static Task<bool> TryRunPowerUnlockTaskAsync(bool enabled, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-power-unlock", enabled.ToString()));

    internal static Task<bool> TryRunDgpuTaskAsync(bool enabled, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-dgpu", enabled.ToString()));

    internal static Task<bool> TryRunFnLockTaskAsync(bool standardFKeys)
        => Task.Run(() => TryRunTask(Elevation.Interactive, "--apply-fn-lock", standardFKeys.ToString()));

    internal static Task<bool> TryRunSpatialAudioTaskAsync(bool spatial)
        => Task.Run(() => TryRunTask(Elevation.Interactive, "--apply-spatial-audio", spatial.ToString()));

    internal static Task<bool> TryRunDustCleanTaskAsync(bool enabled)
        => Task.Run(() => TryRunTask(Elevation.Interactive, "--apply-dust-clean", enabled.ToString()));

    internal static Task<bool> TryRunLidPowerOnTaskAsync(bool enabled)
        => Task.Run(() => TryRunTask(Elevation.Interactive, "--apply-lid-power-on", enabled.ToString()));

    internal static Task<bool> TryRunHunterTaskAsync(bool enabled, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-hunter", enabled.ToString()));

    internal static Task<bool> TryRunBiosPowerModeTaskAsync(byte rawModeCode, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-bios-power-mode", rawModeCode.ToString()));

    internal static Task<bool> TryRunChargeTurboTaskAsync(bool enabled)
        => Task.Run(() => TryRunTask(Elevation.Interactive, "--apply-charge-turbo", enabled.ToString()));

    internal static Task<bool> TryRunGpuOcTaskAsync(int coreMhz, int memMhz, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-gpu-oc", $"{coreMhz},{memMhz}"));

    internal static Task<bool> TryRunIdleServicesTaskAsync(string spec, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-idle-services", spec));

    internal static Task<bool> TryRunHygieneTaskAsync(string spec, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-hygiene", spec));

    internal static bool TryRunGpuOcTaskSync(int coreMhz, int memMhz, Elevation elevation = Elevation.Never)
        => TryRunTask(elevation, "--apply-gpu-oc", $"{coreMhz},{memMhz}");

    internal static Task<bool> TryRunGpuClockLimitTaskAsync(int maxClockMhz, Elevation elevation = Elevation.Interactive)
        => Task.Run(() => TryRunTask(elevation, "--apply-gpu-clock-limit", maxClockMhz.ToString()));

    internal static bool TryRunGpuClockLimitTaskSync(int maxClockMhz, Elevation elevation = Elevation.Never)
        => TryRunTask(elevation, "--apply-gpu-clock-limit", maxClockMhz.ToString());

    internal static Task<bool> TryReadSensorsTaskAsync()
        => Task.Run(() => TryReadSensorsTask(Elevation.UnlessDeclined));

    internal static Task<bool> TryReadSensorsInteractiveAsync()
        => Task.Run(() => TryReadSensorsTask(Elevation.Interactive));

    /// <summary>Тихое восстановление батареи без показа UAC.</summary>
    internal static Task<bool> TryRunBatteryTaskSilentlyAsync(BatteryProtectionMode mode)
        => Task.Run(() => TryRunTask(Elevation.Never, "--apply-battery-mode", mode.ToString()));

    /// <summary>Применение уровня и таймаута подсветки одной командой.</summary>
    internal static Task<bool> TryRunBacklightStateTaskSilentlyAsync(KeyboardBacklightLevel level, ushort seconds)
        => TryRunBacklightStateTaskAsync(level, seconds, Elevation.Never);

    internal static Task<bool> TryReadSensorsSilentlyAsync()
        => Task.Run(() => TryReadSensorsTask(Elevation.Never));

    internal static bool IsElevationDeclined()
    {
        int cached = _elevationDeclinedCache;
        if (cached >= 0)
            return cached != 0;

        bool declined = false;
        try { declined = HardwareSettings.ElevationDeclinedByUser; } catch { }
        _elevationDeclinedCache = declined ? 1 : 0;
        return declined;
    }

    /// <summary>Запоминает отказ от UAC между перезапусками, чтобы фоновые действия больше не спрашивали.</summary>
    internal static void NoteElevationDeclined()
    {
        _elevationDeclinedCache = 1;
        try { HardwareSettings.ElevationDeclinedByUser = true; } catch { }
    }

    /// <summary>Сбрасывает флаг отказа от UAC после успешного запуска с правами администратора.</summary>
    internal static void ResetElevationDeclined()
    {
        _elevationDeclinedCache = 0;
        try
        {
            if (HardwareSettings.ElevationDeclinedByUser)
                HardwareSettings.ElevationDeclinedByUser = false;
        }
        catch { }
    }

    private static bool TryReadSensorsTask(Elevation elevation)
    {
        var requestId = Guid.NewGuid().ToString("N");
        if (!TryRunTask(elevation, "--read-sensors", requestId))
            return false;

        return WaitFor(
            () => HardwareSettings.SensorSnapshot?.StartsWith(requestId + '|', StringComparison.Ordinal) == true,
            5000);
    }

    private const uint RegNotifyChangeLastSet = 0x00000004;

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern int RegNotifyChangeKeyValue(
        SafeRegistryHandle hKey,
        bool bWatchSubtree,
        uint dwNotifyFilter,
        SafeWaitHandle hEvent,
        bool fAsynchronous);

    /// <summary>Ожидает завершения фоновой команды по событию изменения реестра или короткому таймауту.</summary>
    private static bool WaitFor(Func<bool> completed, int timeoutMilliseconds)
    {
        if (completed())
            return true;

        var deadline = Environment.TickCount64 + timeoutMilliseconds;
        if (AppPaths.IsPortable)
        {
            while (!completed() && Environment.TickCount64 < deadline)
                Thread.Sleep(25);
            return completed();
        }
        try
        {
            using var changedEvent = new AutoResetEvent(false);
            using var key = Registry.CurrentUser.OpenSubKey(AppSettingsStore.RegistryPath, writable: false);
            if (key is not null)
            {
                while (true)
                {
                    int rc = RegNotifyChangeKeyValue(key.Handle, false, RegNotifyChangeLastSet, changedEvent.SafeWaitHandle, true);
                    if (completed())
                        return true;
                    if (rc != 0)
                        break;

                    long remainingMs = deadline - Environment.TickCount64;
                    if (remainingMs <= 0)
                        return false;

                    changedEvent.WaitOne((int)Math.Min(remainingMs, int.MaxValue));
                    if (completed())
                        return true;
                    if (Environment.TickCount64 >= deadline)
                        return false;
                }
            }
        }
        catch
        {
        }

        var delay = 5;
        while (true)
        {
            if (completed())
                return true;
            if (Environment.TickCount64 >= deadline)
                return false;
            Thread.Sleep(delay);
            if (delay < 50)
                delay *= 2;
        }
    }

    /// <summary>Точка входа фоновой задачи для выполнения отложенной команды.</summary>
    internal static int RunPendingCommand()
    {
        var command = HardwareSettings.PendingHardwareCommand;
        if (string.IsNullOrEmpty(command))
        {
            // Задача успела стартовать уже после того, как вызывающий сдался и снял команду.
            AppLog.Error("Privileged instance found no pending command");
            return 2;
        }

        HardwareSettings.PendingHardwareCommand = null;
        var parts = command.Split(CommandSeparator);
        if (parts.Length != 3)
        {
            AppLog.Error($"Malformed pending hardware command: {command}");
            return 2;
        }

        var (requestId, argument, value) = (parts[0], parts[1], parts[2]);
        try
        {
            var exitCode = Execute(argument, value) ? 0 : 2;
            HardwareSettings.HardwareCommandResult = string.Join(CommandSeparator, requestId, exitCode);
            return exitCode;
        }
        catch (Exception exception)
        {
            AppLog.Error($"Privileged hardware command failed: {argument} {value}", exception);
            HardwareSettings.HardwareCommandResult = string.Join(CommandSeparator, requestId, 1, exception.Message);
            return 1;
        }
    }

    internal static bool IsAllowedPrivilegedCommand(string? argument) => argument switch
    {
        "--apply-keyboard-backlight"
        or "--apply-keyboard-backlight-timeout"
        or BacklightStateArgument
        or "--apply-battery-mode"
        or "--apply-dgpu"
        or "--apply-fn-lock"
        or "--apply-spatial-audio"
        or "--apply-dust-clean"
        or "--apply-power-unlock"
        or "--apply-lid-power-on"
        or "--apply-hunter"
        or "--apply-bios-power-mode"
        or "--apply-charge-turbo"
        or "--apply-gpu-oc"
        or "--apply-gpu-clock-limit"
        or "--apply-idle-services"
        or "--apply-hygiene"
        or "--apply-camera-off"
        or "--apply-camera-pnp"
        or "--apply-camera-bios-restore"
        or "--apply-camera-bios-sync"
        or "--apply-camera-bios-test"
        or "--apply-camera-mft-chain"
        or "--apply-touchpad-enabled"
        or "--apply-touchscreen-disabled"
        or "--apply-vbs-hvci"
        or "--apply-kvm-hibernate"
        or "--apply-fan-full-speed"
        or "--apply-elevated-startup"
        or "--grant-brightness-access"
        or "--grant-camera-access"
        or "--startup-batch"
        or "--read-sensors" => true,
        _ => false
    };

    /// <summary>Выполняет команду; false - команда или её значение не разобраны.</summary>
    private static bool Execute(string argument, string value)
    {
        switch (argument)
        {
            case "--apply-keyboard-backlight" when Enum.TryParse<KeyboardBacklightLevel>(value, true, out var level):
                new KeyboardBacklightController().SetLevel(level);
                return true;
            case "--apply-keyboard-backlight-timeout" when ushort.TryParse(value, out var seconds):
                new KeyboardBacklightController().SetTimeout(seconds);
                return true;
            case BacklightStateArgument when TryParseBacklightState(value, out var stateLevel, out var stateSeconds):
                new KeyboardBacklightController().SetState(stateLevel, stateSeconds);
                return true;
            case "--apply-battery-mode" when Enum.TryParse<BatteryProtectionMode>(value, true, out var mode):
                new BatteryProtectionController().SetMode(mode);
                return true;
            case "--apply-dgpu" when bool.TryParse(value, out var dgpuEnabled):
                return GpuController.SetDgpuStateDirect(dgpuEnabled);
            case "--apply-fn-lock" when bool.TryParse(value, out var fnLock):
                FnLockController.SetEnabled(fnLock);
                return true;
            case "--apply-spatial-audio" when bool.TryParse(value, out var spatial):
                SpatialAudioController.SetSpatialEnabled(spatial);
                return true;
            case "--apply-dust-clean" when bool.TryParse(value, out var dustClean):
                FanCoolingController.SetDustCleanEnabled(dustClean);
                return true;
            case "--apply-power-unlock" when bool.TryParse(value, out var enabled):
                new PowerUnlockController().SetEnabled(enabled);
                return true;
            case "--apply-lid-power-on" when bool.TryParse(value, out var lidPowerOn):
                LidPowerOnController.SetEnabled(lidPowerOn);
                return true;
            case "--apply-hunter" when bool.TryParse(value, out var hunterEnabled):
                HunterModeController.SetEnabled(hunterEnabled);
                return true;
            case "--apply-bios-power-mode" when byte.TryParse(value, out var rawBiosMode):
                BiosPowerModeController.SetRawMode(rawBiosMode);
                return true;
            case "--apply-charge-turbo" when bool.TryParse(value, out var chargeTurbo):
                ChargeTurboController.SetEnabled(chargeTurbo);
                return true;
            case "--apply-camera-off" when bool.TryParse(value, out var cameraOff):
                CameraMuteController.SetCameraOff(cameraOff);
                return true;
            case "--apply-camera-pnp" when bool.TryParse(value, out var cameraPnpOff):
                return CameraMuteController.SetCameraPnpOnly(cameraPnpOff);
            case "--apply-camera-bios-restore":
                return CameraMuteController.TryRestoreSavedCameraBiosModel();
            case "--apply-camera-bios-sync" when bool.TryParse(value, out var cameraSpoofOff):
                return CameraMuteController.TrySyncBiosSpoofForOsdState(cameraSpoofOff);
            case "--apply-camera-bios-test":
                return CameraMuteController.TryApplyCameraBiosTestModel(value);
            case "--apply-camera-mft-chain":
                return CameraMuteController.TryApplyMultipinMftChainCommand(value);
            case "--apply-touchpad-enabled" when bool.TryParse(value, out var tpEn):
                return ExperimentalController.SetTouchpadEnabledDirect(tpEn);
            case "--apply-touchscreen-disabled" when bool.TryParse(value, out var tsDis):
                return ExperimentalController.SetTouchscreenDisabledDirect(tsDis);
            case "--apply-vbs-hvci" when bool.TryParse(value, out var vbsEn):
                return ExperimentalController.SetVbsHvciEnabledDirect(vbsEn);
            case "--apply-kvm-hibernate" when bool.TryParse(value, out var kvmHib):
                return ExperimentalController.ApplyKvmAcHibernatePolicy(kvmHib);
            case "--apply-fan-full-speed" when bool.TryParse(value, out var fanFull):
                FanCoolingController.SetFullSpeedEnabled(fanFull);
                return true;
            case "--apply-elevated-startup" when bool.TryParse(value, out var elevatedStartup):
                return StartupManager.SetElevatedStartupTask(elevatedStartup);
            case "--apply-idle-services":
                return IdleTriggerService.RunCli(value) == 0;
            case "--apply-hygiene":
                return SystemHygieneService.RunCli(value) == 0;
            case "--apply-gpu-oc":
                return GpuOverclockController.RunCli(value) == 0;
            case "--apply-gpu-clock-limit":
                return GpuOverclockController.RunClockLimitCli(value) == 0;
            case "--grant-brightness-access":
                HonorAcpiDirect.GrantAccess();
                return true;
            case "--grant-camera-access":
                CameraMuteController.GrantAccess();
                return true;
            case "--startup-batch":
                return ExecuteStartupBatch(value);
            case "--read-sensors":
                HardwareSensorController.ReadAndStore(value);
                return true;
            default:
                return false;
        }
    }

    internal static bool ExecuteStartupBatch(string? requestId)
    {
        try { HonorAcpiDirect.GrantAccess(); } catch (Exception ex) { AppLog.Info($"StartupBatch: brightness ACL skipped: {ex.Message}"); }
        try { CameraMuteController.GrantAccess(); } catch (Exception ex) { AppLog.Info($"StartupBatch: camera ACL skipped: {ex.Message}"); }
        if (!string.IsNullOrWhiteSpace(requestId))
        {
            try { HardwareSensorController.ReadAndStore(requestId); }
            catch (Exception ex) { AppLog.Info($"StartupBatch: initial sensor read skipped: {ex.Message}"); }
        }
        return true;
    }

    internal static bool DoesTaskOwnerMatch(string? taskUserId, string? currentUserName, string? currentUserSid)
    {
        if (string.IsNullOrWhiteSpace(taskUserId))
            return true;

        string trimmed = taskUserId.Trim();
        if (!string.IsNullOrWhiteSpace(currentUserSid)
            && trimmed.Equals(currentUserSid.Trim(), StringComparison.OrdinalIgnoreCase))
            return true;
        if (!string.IsNullOrWhiteSpace(currentUserName)
            && trimmed.Equals(currentUserName.Trim(), StringComparison.OrdinalIgnoreCase))
            return true;

        static string BareUser(string s)
        {
            int slash = s.LastIndexOf('\\');
            return slash >= 0 && slash + 1 < s.Length ? s[(slash + 1)..] : s;
        }
        return !string.IsNullOrWhiteSpace(currentUserName)
            && BareUser(trimmed).Equals(BareUser(currentUserName.Trim()), StringComparison.OrdinalIgnoreCase);
    }

    internal static bool TryParseBacklightState(string? value, out KeyboardBacklightLevel level, out ushort seconds)
    {
        level = default;
        seconds = 0;
        if (string.IsNullOrEmpty(value))
            return false;
        var separator = value.IndexOf(',');
        return separator > 0
            && Enum.TryParse(value.AsSpan(0, separator), true, out level)
            && ushort.TryParse(value.AsSpan(separator + 1), out seconds);
    }

    /// <summary>Отправляет команду фоновой задаче и ожидает результата.</summary>
    private static bool TryRunTask(Elevation elevation, string argument, string value)
    {
        lock (RunLock)
        {
            if (ExtendedTools.IsAdmin() && IsAllowedPrivilegedCommand(argument))
            {
                try
                {
                    return Execute(argument, value);
                }
                catch (Exception ex)
                {
                    AppLog.Error($"Direct privileged hardware command failed: {argument} {value}", ex);
                    throw new PrivilegedCommandException(ex.Message);
                }
            }

            if (!AreTasksAvailable())
                return CanElevate(elevation) && RunElevatedAndInstall(argument, value);

            var requestId = Guid.NewGuid().ToString("N");
            dynamic? service = null;
            dynamic? folder = null;
            dynamic? task = null;
            dynamic? runningTask = null;
            try
            {
                service = CreateService();
                folder = service.GetFolder("\\");
                task = GetCurrentOrLegacyTask(folder);
                HardwareSettings.HardwareCommandResult = null;
                HardwareSettings.PendingHardwareCommand = string.Join(CommandSeparator, requestId, argument, value);
                runningTask = task.Run(null);

                if (!WaitFor(() => HardwareSettings.PendingHardwareCommand is null, PickupTimeoutMilliseconds))
                {
                    // Задача не ответила: возможно, она указывает на прежний путь
                    // приложения. Следующая команда проверит регистрацию заново.
                    _tasksVerified = false;
                    return false;
                }
            }
            catch (Exception exception)
            {
                _tasksVerified = false;
                AppLog.Error($"Could not run privileged hardware command: {argument} {value}", exception);
                return false;
            }
            finally
            {
                HardwareSettings.PendingHardwareCommand = null;
                Release(runningTask);
                Release(task);
                Release(folder);
                Release(service);
            }

            return WaitForResult(requestId, argument);
        }
    }

    internal static bool CanElevateForTest(Elevation elevation, bool declined) => elevation switch
    {
        Elevation.Interactive => true,
        Elevation.UnlessDeclined => !declined,
        _ => false
    };

    private static bool CanElevate(Elevation elevation)
        => CanElevateForTest(elevation, IsElevationDeclined());

    /// <summary>Итог команды, которую привилегированный экземпляр уже забрал.</summary>
    private static bool WaitForResult(string requestId, string argument)
    {
        string[]? result = null;
        if (!WaitFor(() =>
            {
                result = HardwareSettings.HardwareCommandResult?.Split(CommandSeparator);
                return result is { Length: >= 2 } && result[0] == requestId;
            }, ResultTimeoutMilliseconds)
            || result is null)
        {
            if (!string.Equals(_lastNoResultArgLogged, argument, StringComparison.Ordinal))
            {
                _lastNoResultArgLogged = argument;
                AppLog.Error($"Privileged hardware command {argument} returned no result");
            }
            return false;
        }

        if (string.Equals(_lastNoResultArgLogged, argument, StringComparison.Ordinal))
            _lastNoResultArgLogged = null;
        HardwareSettings.HardwareCommandResult = null;
        return result[1] switch
        {
            "0" => true,
            "1" => throw new PrivilegedCommandException(result.Length > 2 && !string.IsNullOrWhiteSpace(result[2])
                ? result[2]
                : L.T("Команда оборудования не выполнена.",
                    "The hardware command failed.",
                    "硬件命令执行失败。")),
            _ => false
        };
    }

    private static bool RunElevatedAndInstall(string argument, string value)
    {
        using var _ = TrayCommandPopup.SuppressAutoCloseScope(postGraceMs: 500, restoreFocusOnExit: true);
        var startInfo = new ProcessStartInfo(GetExecutablePath())
        {
            UseShellExecute = true,
            Verb = "runas"
        };
        startInfo.ArgumentList.Add(argument switch
        {
            "--startup-batch" => "--startup-batch",
            _ => argument.Replace("--apply-", "--set-", StringComparison.Ordinal)
        });
        startInfo.ArgumentList.Add(value);
        if (AppPaths.IsPortable)
            startInfo.ArgumentList.Add(AppPaths.PortableArg);
        if (SafeModeService.IsSafeMode)
            startInfo.ArgumentList.Add(SafeModeService.SafeModeArg);

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
                return false;
            process.WaitForExit();
            if (process.ExitCode == 0)
                ResetElevationDeclined();
            return process.ExitCode == 0;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            NoteElevationDeclined();
            throw;
        }
        catch (Exception exception)
        {
            AppLog.Error("Could not initialize privileged hardware control", exception);
            return false;
        }
    }

    private static void DeleteTask(dynamic folder, string name)
    {
        try
        {
            folder.DeleteTask(name, 0);
        }
        catch (FileNotFoundException)
        {
        }
        catch (COMException exception) when ((uint)exception.HResult == 0x80070002)
        {
        }
    }

    private static dynamic CreateService()
    {
        var serviceType = Type.GetTypeFromProgID("Schedule.Service")
            ?? throw new InvalidOperationException("Windows Task Scheduler is unavailable.");
        dynamic service = Activator.CreateInstance(serviceType)!;
        service.Connect();
        return service;
    }

    private static string GetExecutablePath() => Environment.ProcessPath
        ?? throw new InvalidOperationException("Could not determine the path to MagicTray.exe.");

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
            Marshal.FinalReleaseComObject(value);
    }

    internal static string GetTaskDiagnosticStatus()
    {
        dynamic? service = null;
        dynamic? folder = null;
        dynamic? task = null;
        dynamic? definition = null;
        dynamic? action = null;
        try
        {
            service = CreateService();
            folder = service.GetFolder("\\");
            task = GetCurrentOrLegacyTask(folder);
            bool enabled = Convert.ToBoolean(task.Enabled);
            int stateCode = Convert.ToInt32(task.State);
            string state = stateCode switch
            {
                1 => "Disabled",
                2 => "Queued",
                3 => "Ready",
                4 => "Running",
                _ => $"Unknown({stateCode})"
            };
            definition = task.Definition;
            action = definition.Actions.Item(1);
            var executablePath = Convert.ToString(action.Path);
            var taskUserId = Convert.ToString(definition.Principal.UserId);
            var currentIdentity = WindowsIdentity.GetCurrent();
            bool ownerMatches = DoesTaskOwnerMatch(taskUserId, currentIdentity.Name, currentIdentity.User?.Value);
            const string expectedArgs = "--run-pending-hardware-command";
            bool matchesExe = !string.IsNullOrWhiteSpace(executablePath)
                && File.Exists(executablePath)
                && string.Equals(Path.GetFullPath(executablePath), Path.GetFullPath(GetExecutablePath()), StringComparison.OrdinalIgnoreCase)
                && string.Equals(Convert.ToString(action.Arguments)?.Trim(), expectedArgs, StringComparison.Ordinal);
            return $"Installed=True, Enabled={enabled}, State={state}, MatchesExe={matchesExe}, OwnerMatches={ownerMatches}";
        }
        catch (FileNotFoundException)
        {
            return "Installed=False";
        }
        catch (COMException exception) when ((uint)exception.HResult == 0x80070002)
        {
            return "Installed=False";
        }
        catch (Exception ex)
        {
            return $"Unavailable ({ex.GetType().Name}: 0x{ex.HResult:X})";
        }
        finally
        {
            Release(action);
            Release(definition);
            Release(task);
            Release(folder);
            Release(service);
        }
    }
}
