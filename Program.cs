using System.Diagnostics;

namespace MagicTray;

internal static class Program
{
    /// <summary>
    /// Применяет одну аппаратную настройку. Возвращает false, если значение
    /// аргумента не разобрано; при отказе оборудования бросает исключение.
    /// </summary>
    private delegate bool HardwareAction(string? value);

    /// <summary>
    /// Без аргументов приложение работает как значок в трее. С аргументами это
    /// служебный запуск одной командой:
    ///
    /// - --set-*   запуск с повышением прав через UAC: применяет настройку,
    ///             регистрирует фоновую задачу и показывает ошибку пользователю;
    /// - --apply-* тот же набор настроек из фоновой задачи, молча;
    /// - --export-drivers &lt;архив&gt; и --import-drivers &lt;источник&gt;  перенос
    ///             драйверов с повышением прав: итог родительский процесс читает из файла;
    /// - --run-pending-hardware-command  точка входа самой фоновой задачи;
    /// - --restart-after &lt;pid&gt;  запуск после самообновления: ждём выхода прежней сборки;
    /// - --self-check [путь]  пассивная самодиагностика железа и окружения без запуска трея и без пробуждения dGPU.
    /// </summary>
    [STAThread]
    private static int Main(string[] args)
    {
        AppPaths.Initialize(args);
        if (args.Length == 0 || args.All(a =>
            string.Equals(a, SafeModeService.SafeModeArg, StringComparison.OrdinalIgnoreCase)
            || string.Equals(a, AppPaths.PortableArg, StringComparison.OrdinalIgnoreCase)
            || string.Equals(a, "--open-mini-monitor", StringComparison.OrdinalIgnoreCase)
            || string.Equals(a, OpenBenchmarkArg, StringComparison.OrdinalIgnoreCase)))
            return RunTray(args);

        var filteredArgs = args
            .Where(a => !string.Equals(a, AppPaths.PortableArg, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        bool hasSafeModeArg = filteredArgs.Any(a => string.Equals(a, SafeModeService.SafeModeArg, StringComparison.OrdinalIgnoreCase));
        if (hasSafeModeArg)
            SafeModeService.IsSafeMode = true;
        var cliArgs = filteredArgs
            .Where(a => !string.Equals(a, SafeModeService.SafeModeArg, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (cliArgs.Length == 0)
            return RunTray(args);

        // Pin working directory to the system folder in CLI/elevated modes to block cwd hijacking.
        try { Environment.CurrentDirectory = Environment.SystemDirectory; } catch { }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
                AppLog.Error($"Unhandled CLI exception ({cliArgs[0]})", ex);
            else
                AppLog.Error($"Unhandled non-Exception CLI termination ({cliArgs[0]}): {e.ExceptionObject}");
        };
        TaskScheduler.UnobservedTaskException += (_, e) => SafeModeService.HandleUnobservedTaskException(e);

        var value = cliArgs.Length > 1 ? cliArgs[1] : null;
        try
        {
            return cliArgs[0] switch
        {
            "--wake-noop" => 0,
            "--set-battery-mode" => Interactive(AlsoRegister(SetBatteryMode), value),
            "--set-power-unlock" => Interactive(AlsoRegister(SetPowerUnlock), value),
            "--set-gpu-oc" => SetGpuOcAndRegister(value ?? string.Empty),
            "--set-gpu-clock-limit" => SetGpuClockLimitAndRegister(value ?? string.Empty),
            "--set-idle-services" => IdleTriggerService.RunCli(value ?? string.Empty),
            "--set-hygiene" => SystemHygieneService.RunCli(value ?? string.Empty),
            "--set-dgpu" => Interactive(AlsoRegister(SetDgpu), value),
            "--set-fn-lock" => Interactive(AlsoRegister(SetFnLock), value),
            "--set-spatial-audio" => Interactive(AlsoRegister(SetSpatialAudio), value),
            "--set-dust-clean" => Interactive(AlsoRegister(SetDustClean), value),
            "--set-lid-power-on" => Interactive(AlsoRegister(SetLidPowerOn), value),
            "--set-hunter" => Interactive(AlsoRegister(SetHunterMode), value),
            "--set-bios-power-mode" => Interactive(AlsoRegister(SetBiosPowerMode), value),
            "--set-charge-turbo" => Interactive(AlsoRegister(SetChargeTurbo), value),
            "--set-keyboard-backlight" => Interactive(AlsoRegister(SetKeyboardBacklight), value),
            "--set-keyboard-backlight-timeout" => Interactive(AlsoRegister(SetKeyboardBacklightTimeout), value),
            "--set-keyboard-backlight-state" => Interactive(AlsoRegister(SetKeyboardBacklightState), value),
            "--set-camera-off" => Interactive(AlsoRegister(SetCameraOff), value),
            "--set-camera-pnp" => Interactive(AlsoRegister(SetCameraPnp), value),
            "--set-camera-bios-restore" => Interactive(AlsoRegister(SetCameraBiosRestore), value),
            "--set-camera-bios-sync" => Interactive(AlsoRegister(SetCameraBiosSync), value),
            "--set-camera-bios-test" => Interactive(AlsoRegister(SetCameraBiosTest), value),
            "--set-camera-mft-chain" => Interactive(AlsoRegister(SetCameraMftChain), value),
            "--set-touchpad-enabled" => Interactive(AlsoRegister(SetTouchpadEnabled), value),
            "--set-touchscreen-disabled" => Interactive(AlsoRegister(SetTouchscreenDisabled), value),
            "--set-vbs-hvci" => Interactive(AlsoRegister(SetVbsHvci), value),
            "--set-kvm-hibernate" => Interactive(AlsoRegister(SetKvmHibernate), value),
            "--set-fan-full-speed" => Interactive(AlsoRegister(SetFanFullSpeed), value),
            "--set-elevated-startup" => Interactive(AlsoRegister(SetElevatedStartup), value),
            "--read-sensors" => Interactive(AlsoRegister(ReadSensors), value),
            "--startup-batch" => Logged(AlsoRegister(RunStartupBatch), value, "Could not run startup batch initialization"),

            "--apply-battery-mode" => Silent(SetBatteryMode, value),
            "--apply-power-unlock" => Silent(SetPowerUnlock, value),
            "--apply-gpu-oc" => GpuOverclockController.RunCli(value ?? string.Empty),
            "--apply-gpu-clock-limit" => GpuOverclockController.RunClockLimitCli(value ?? string.Empty),
            "--apply-idle-services" => IdleTriggerService.RunCli(value ?? string.Empty),
            "--apply-hygiene" => SystemHygieneService.RunCli(value ?? string.Empty),
            "--apply-dgpu" => Silent(SetDgpu, value),
            "--apply-fn-lock" => Silent(SetFnLock, value),
            "--apply-spatial-audio" => Silent(SetSpatialAudio, value),
            "--apply-dust-clean" => Silent(SetDustClean, value),
            "--apply-lid-power-on" => Silent(SetLidPowerOn, value),
            "--apply-hunter" => Silent(SetHunterMode, value),
            "--apply-bios-power-mode" => Silent(SetBiosPowerMode, value),
            "--apply-charge-turbo" => Silent(SetChargeTurbo, value),
            "--apply-keyboard-backlight" => Silent(SetKeyboardBacklight, value),
            "--apply-keyboard-backlight-timeout" => Silent(SetKeyboardBacklightTimeout, value),
            "--apply-keyboard-backlight-state" => Silent(SetKeyboardBacklightState, value),
            "--apply-camera-off" => Silent(SetCameraOff, value),
            "--apply-camera-pnp" => Silent(SetCameraPnp, value),
            "--apply-camera-bios-restore" => Silent(SetCameraBiosRestore, value),
            "--apply-camera-bios-sync" => Silent(SetCameraBiosSync, value),
            "--apply-camera-bios-test" => Silent(SetCameraBiosTest, value),
            "--apply-camera-mft-chain" => Silent(SetCameraMftChain, value),
            "--apply-touchpad-enabled" => Silent(SetTouchpadEnabled, value),
            "--apply-touchscreen-disabled" => Silent(SetTouchscreenDisabled, value),
            "--apply-vbs-hvci" => Silent(SetVbsHvci, value),
            "--apply-kvm-hibernate" => Silent(SetKvmHibernate, value),
            "--apply-fan-full-speed" => Silent(SetFanFullSpeed, value),
            "--apply-elevated-startup" => Silent(SetElevatedStartup, value),

            // Приходит и со значением (через фоновую задачу), и без него,
            // когда задача ещё не установлена и приложение поднимается через UAC.
            // Пользователь этот запуск не инициировал, поэтому окно с ошибкой не показываем.
            "--grant-brightness-access" => Logged(AlsoRegister(GrantBrightnessAccess), value,
                "Could not grant Honor ACPI brightness access"),

            // Тоже приходит без участия человека - по первому нажатию F8.
            "--grant-camera-access" => Logged(AlsoRegister(GrantCameraAccess), value,
                "Could not grant camera switch access"),

            // Дочерний процесс окна драйверов: работает молча, результат
            // передаёт файлом, поэтому обёртки с MessageBox ему не нужны.
            "--export-drivers" => AppPaths.TryResolveRootedCliPath(value, out var exportPath)
                ? DriverTransferService.Export(exportPath, cliArgs.Length > 2 ? cliArgs[2] : null)
                : 2,
            "--import-drivers" => AppPaths.TryResolveRootedCliPath(value, out var importPath)
                ? DriverTransferService.Import(importPath, cliArgs.Length > 2 ? cliArgs[2] : null)
                : 2,

            "--install-privileged-tasks" => Interactive(InstallPrivilegedTasks, value),
            "--uninstall-privileged-tasks" => Interactive(UninstallPrivilegedTasks, value),
            "--run-pending-hardware-command" => PrivilegedHardware.RunPendingCommand(),
            "--replace-app" when cliArgs.Length >= 5 => ApplicationUpdateService.RunReplaceCli(cliArgs[1], cliArgs[2], cliArgs[3], cliArgs[4]),
            "--restart-after" => RunTrayAfter(value, args),
            "--circle-search" => RunCircleSearchCommand(args),
            "--self-check" => SelfCheckService.RunCli(cliArgs.Length > 1 ? cliArgs[1..] : []),
            "--collect-admin-diagnostics" => AppPaths.TryResolveRootedCliPath(value, out var diagPath) ? SettingsBackupService.RunAdminDiagnosticsCli(diagPath) : 2,

            _ => RunTray(args)
        };
        }
        catch (Exception ex)
        {
            AppLog.Error($"Unhandled CLI exception ({cliArgs[0]})", ex);
            return 1;
        }
    }

    /// <summary>
    /// Запуск обновлённой сборки: прежний процесс ещё держит mutex
    /// единственного экземпляра, поэтому сначала дожидаемся его выхода.
    /// </summary>
    private static int RunTrayAfter(string? processIdText, string[] args)
    {
        if (int.TryParse(processIdText, out var processId))
        {
            try
            {
                using var previous = Process.GetProcessById(processId);
                previous.WaitForExit(TimeSpan.FromSeconds(30));
            }
            catch (ArgumentException)
            {
                // Прежний процесс уже завершился.
            }
        }

        return RunTray(args);
    }

    internal static void EnsureNormalProcessPriority()
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            if (proc.PriorityClass is ProcessPriorityClass.BelowNormal or ProcessPriorityClass.Idle)
                proc.PriorityClass = ProcessPriorityClass.Normal;
        }
        catch { }
    }

    internal const string SingleInstanceMutexName = "MagicTray.SingleInstance";
    internal const string OpenBenchmarkArg = "--open-benchmark";
    internal const string JustUpdatedArg = "--just-updated";

    internal static bool ShouldOpenBenchmarkOnStart(string[]? args)
        => args?.Any(a => string.Equals(a, OpenBenchmarkArg, StringComparison.OrdinalIgnoreCase)) == true;

    internal static bool ShouldShowWhatsNewOnStart(string[]? args)
        => args?.Any(a => string.Equals(a, JustUpdatedArg, StringComparison.OrdinalIgnoreCase)) == true;

    internal enum SingleInstanceConflictAction
    {
        TakeOverElevated = 0,
        ActivateExisting = 1,
        ShowPortableAlreadyRunningNotice = 2
    }

    internal static bool ShouldTakeOverSingleInstance(bool currentIsAdmin, bool otherNonAdminRunning, bool isPortable = false)
        => !isPortable && currentIsAdmin && otherNonAdminRunning;

    internal static SingleInstanceConflictAction ResolveSingleInstanceConflict(
        bool isPortable,
        bool currentIsAdmin,
        bool otherNonAdminRunning)
    {
        if (isPortable)
            return SingleInstanceConflictAction.ShowPortableAlreadyRunningNotice;

        return ShouldTakeOverSingleInstance(currentIsAdmin, otherNonAdminRunning, isPortable: false)
            ? SingleInstanceConflictAction.TakeOverElevated
            : SingleInstanceConflictAction.ActivateExisting;
    }

    private static bool HasOtherNonAdminMagicTrayProcess()
    {
        try
        {
            int currentPid = Environment.ProcessId;
            using var currentProc = Process.GetCurrentProcess();
            int currentSessionId = currentProc.SessionId;
            string currentName = currentProc.ProcessName;

            var names = string.Equals(currentName, "MagicTray", StringComparison.OrdinalIgnoreCase)
                ? new[] { currentName }
                : new[] { currentName, "MagicTray" };

            var seen = new HashSet<int> { currentPid };
            foreach (string name in names)
            {
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    using (proc)
                    {
                        int pid = proc.Id;
                        if (!seen.Add(pid) || proc.SessionId != currentSessionId)
                            continue;

                        if (NativeMethods.TryIsProcessElevated(pid, out bool elevated) && !elevated)
                            return true;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("HasOtherNonAdminMagicTrayProcess check failed", ex);
        }

        return false;
    }

    private static Mutex? TryWaitForSingleInstanceTakeover(TimeSpan timeout, int pollIntervalMs = 100)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            Thread.Sleep(pollIntervalMs);
            var candidate = new Mutex(false, SingleInstanceMutexName, out bool createdNew);
            if (createdNew)
                return candidate;
            candidate.Dispose();
        }

        return null;
    }

    private static int RunTray(string[]? args = null, bool launchCircleSearchOnStart = false)
    {
        Mutex? mutex = new Mutex(false, SingleInstanceMutexName, out var createdNew);
        bool ownSession = false;
        try
        {
            if (!createdNew)
            {
                var conflictAction = ResolveSingleInstanceConflict(
                    AppPaths.IsPortable,
                    ExtendedTools.IsAdmin(),
                    HasOtherNonAdminMagicTrayProcess());

                if (conflictAction == SingleInstanceConflictAction.ShowPortableAlreadyRunningNotice)
                {
                    AppSettingsStore.EnsurePortableLoaded();
                    ApplicationConfiguration.Initialize();
                    System.Windows.Forms.MessageBox.Show(
                        L.T(
                            "MagicTray уже запущен на этом ПК. Закройте текущую копию, если хотите запустить портативную версию с флешки.",
                            "MagicTray is already running on this PC. Close the running instance if you want to launch the portable copy from USB.",
                            "此电脑上已运行 MagicTray。如需从 U 盘运行便携版，请先关闭当前实例。"),
                        "MagicTray",
                        System.Windows.Forms.MessageBoxButtons.OK,
                        System.Windows.Forms.MessageBoxIcon.Information);
                    return 0;
                }

                if (conflictAction == SingleInstanceConflictAction.TakeOverElevated)
                {
                    // Освобождаем собственный дескриптор до ожидания: в Windows именованный
                    // mutex существует, пока открыт хотя бы один его дескриптор.
                    mutex.Dispose();
                    mutex = null;

                    AppLog.Info("Elevated MagicTray detected running standard instance; requesting handover.");
                    NativeMethods.BroadcastExitForElevation();
                    mutex = TryWaitForSingleInstanceTakeover(TimeSpan.FromMilliseconds(3500));
                    if (mutex is not null)
                    {
                        createdNew = true;
                        AppLog.Info("Elevated MagicTray took over single-instance mutex.");
                    }
                }

                if (!createdNew)
                {
                    if (launchCircleSearchOnStart)
                        NativeMethods.BroadcastLaunchCircleSearch();
                    else
                        NativeMethods.BroadcastActivateRunningInstance();
                    return 0;
                }
            }

            ownSession = true;
            EnsureNormalProcessPriority();
            ApplicationConfiguration.Initialize();
            SafeModeService.InitializeForTrayStartup(args ?? []);
            DeckLayoutSettings.EnsureDefaultBenchmarkPinnedOnce();
            bool openMiniMonitor = args?.Any(a => string.Equals(a, "--open-mini-monitor", StringComparison.OrdinalIgnoreCase)) == true;
            bool openBenchmark = ShouldOpenBenchmarkOnStart(args);
            bool justUpdated = ShouldShowWhatsNewOnStart(args);
            Application.Run(new MagicTrayContext(
                launchCircleSearchOnStart: launchCircleSearchOnStart,
                openMiniMonitorOnStart: openMiniMonitor,
                openBenchmarkOnStart: openBenchmark,
                justUpdated: justUpdated));
            SafeModeService.MarkCleanShutdown();
            return 0;
        }
        finally
        {
            if (ownSession)
                SafeModeService.MarkCleanShutdown();
            mutex?.Dispose();
        }
    }

    private static int RunCircleSearchCommand(string[] args)
    {
        using (var probe = new Mutex(false, SingleInstanceMutexName, out var createdNew))
        {
            if (!createdNew)
            {
                NativeMethods.BroadcastLaunchCircleSearch();
                return 0;
            }
        }

        return RunTray(args, launchCircleSearchOnStart: true);
    }

    /// <summary>
    /// Пользовательский запуск: об ошибке нужно сообщить, иначе UAC-окно
    /// просто мигнёт и человек не поймёт, почему настройка не применилась.
    /// </summary>
    private static int Interactive(HardwareAction action, string? value)
    {
        try
        {
            return action(value) ? 0 : 2;
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    /// <summary>Запуск из фоновой задачи: интерфейса нет, результат читается по коду возврата.</summary>
    private static int Silent(HardwareAction action, string? value)
    {
        try
        {
            return action(value) ? 0 : 2;
        }
        catch
        {
            return 1;
        }
    }

    private static int Logged(HardwareAction action, string? value, string message)
    {
        try
        {
            return action(value) ? 0 : 2;
        }
        catch (Exception exception)
        {
            AppLog.Error(message, exception);
            return 1;
        }
    }

    /// <summary>
    /// Добавляет к действию регистрацию фоновой задачи: раз уж процесс
    /// поднят с правами администратора, следующий раз можно обойтись без UAC.
    /// </summary>
    private static HardwareAction AlsoRegister(HardwareAction action) => value =>
    {
        if (!action(value))
            return false;

        PrivilegedHardware.EnsureRegistered();
        return true;
    };

    private static int SetGpuOcAndRegister(string value)
    {
        int code = GpuOverclockController.RunCli(value);
        if (code == 0 && ExtendedTools.IsAdmin())
        {
            try { PrivilegedHardware.EnsureRegistered(); }
            catch { }
        }
        return code;
    }

    private static int SetGpuClockLimitAndRegister(string value)
    {
        int code = GpuOverclockController.RunClockLimitCli(value);
        if (code == 0 && ExtendedTools.IsAdmin())
        {
            try { PrivilegedHardware.EnsureRegistered(); }
            catch { }
        }
        return code;
    }

    private static bool SetBatteryMode(string? value)
    {
        if (!Enum.TryParse<BatteryProtectionMode>(value, true, out var mode))
            return false;

        new BatteryProtectionController().SetMode(mode);
        return true;
    }

    private static bool SetDgpu(string? value)
    {
        if (!bool.TryParse(value, out var enabled))
            return false;

        return GpuController.SetDgpuStateDirect(enabled);
    }

    private static bool SetFnLock(string? value)
    {
        if (!bool.TryParse(value, out var standardFKeys))
            return false;

        FnLockController.SetEnabled(standardFKeys);
        return true;
    }

    private static bool SetSpatialAudio(string? value)
    {
        if (!bool.TryParse(value, out var spatial))
            return false;

        SpatialAudioController.SetSpatialEnabled(spatial);
        return true;
    }

    private static bool SetDustClean(string? value)
    {
        if (!bool.TryParse(value, out var enabled))
            return false;

        FanCoolingController.SetDustCleanEnabled(enabled);
        return true;
    }

    private static bool SetLidPowerOn(string? value)
    {
        if (!bool.TryParse(value, out var enabled))
            return false;

        LidPowerOnController.SetEnabled(enabled);
        return true;
    }

    private static bool SetHunterMode(string? value)
    {
        if (!bool.TryParse(value, out var enabled))
            return false;

        HunterModeController.SetEnabled(enabled);
        return true;
    }

    private static bool SetBiosPowerMode(string? value)
    {
        if (!byte.TryParse(value, out var rawCode))
            return false;

        BiosPowerModeController.SetRawMode(rawCode);
        return true;
    }

    private static bool SetChargeTurbo(string? value)
    {
        if (!bool.TryParse(value, out var enabled))
            return false;

        ChargeTurboController.SetEnabled(enabled);
        return true;
    }

    private static bool SetPowerUnlock(string? value)
    {
        if (!bool.TryParse(value, out var enabled))
            return false;

        new PowerUnlockController().SetEnabled(enabled);
        return true;
    }

    private static bool SetKeyboardBacklight(string? value)
    {
        if (!Enum.TryParse<KeyboardBacklightLevel>(value, true, out var level))
            return false;

        var controller = new KeyboardBacklightController();
        if (level == KeyboardBacklightLevel.Off)
        {
            controller.SetLevel(level);
        }
        else
        {
            ushort hwSeconds = KeyboardBacklightController.ResolveHardwareTimeoutSeconds(
                HardwareSettings.KeyboardBacklightTimeout,
                HardwareSettings.SmartBacklightMouseWake);
            controller.SetState(level, hwSeconds);
        }
        return true;
    }

    private static bool SetKeyboardBacklightTimeout(string? value)
    {
        if (!ushort.TryParse(value, out var seconds))
            return false;

        new KeyboardBacklightController().SetTimeout(seconds);
        return true;
    }

    private static bool SetKeyboardBacklightState(string? value)
    {
        if (!PrivilegedHardware.TryParseBacklightState(value, out var level, out var seconds))
            return false;

        new KeyboardBacklightController().SetState(level, seconds);
        return true;
    }

    private static bool SetCameraOff(string? value)
    {
        if (!bool.TryParse(value, out var off))
            return false;

        CameraMuteController.SetCameraOff(off);
        return true;
    }

    private static bool SetCameraPnp(string? value)
    {
        if (!bool.TryParse(value, out var off))
            return false;

        return CameraMuteController.SetCameraPnpOnly(off);
    }

    private static bool SetCameraBiosRestore(string? _)
        => CameraMuteController.TryRestoreSavedCameraBiosModel();

    private static bool SetCameraBiosSync(string? value)
        => bool.TryParse(value, out var wantOff) && CameraMuteController.TrySyncBiosSpoofForOsdState(wantOff);

    private static bool SetCameraBiosTest(string? value)
        => CameraMuteController.TryApplyCameraBiosTestModel(value);

    private static bool SetCameraMftChain(string? value)
        => CameraMuteController.TryApplyMultipinMftChainCommand(value);

    private static bool SetElevatedStartup(string? value)
        => bool.TryParse(value, out var enabled) && StartupManager.SetElevatedStartupTask(enabled);

    private static bool RunStartupBatch(string? requestId)
        => PrivilegedHardware.ExecuteStartupBatch(requestId);

    private static bool SetTouchpadEnabled(string? value)
        => bool.TryParse(value, out var enabled) && ExperimentalController.SetTouchpadEnabledDirect(enabled);

    private static bool SetTouchscreenDisabled(string? value)
        => bool.TryParse(value, out var disabled) && ExperimentalController.SetTouchscreenDisabledDirect(disabled);

    private static bool SetVbsHvci(string? value)
        => bool.TryParse(value, out var enabled) && ExperimentalController.SetVbsHvciEnabledDirect(enabled);

    private static bool SetKvmHibernate(string? value)
        => bool.TryParse(value, out var prevent) && ExperimentalController.ApplyKvmAcHibernatePolicy(prevent);

    private static bool SetFanFullSpeed(string? value)
    {
        if (!bool.TryParse(value, out var enabled))
            return false;
        FanCoolingController.SetFullSpeedEnabled(enabled);
        return true;
    }

    private static bool ReadSensors(string? requestId)
    {
        if (string.IsNullOrEmpty(requestId))
            return false;

        HardwareSensorController.ReadAndStore(requestId);
        return true;
    }

    // Выдаёт текущему пользователю право вызывать блок данных ACPI-WMI.
    private static bool GrantBrightnessAccess(string? _)
    {
        HonorAcpiDirect.GrantAccess();
        return true;
    }

    // Выдаёт текущему пользователю право переключать камеру.
    private static bool GrantCameraAccess(string? _)
    {
        CameraMuteController.GrantAccess();
        return true;
    }

    private static bool InstallPrivilegedTasks(string? _)
    {
        if (PrivilegedHardware.IsTaskRegistrationBlockedByPortableMode())
            return false;

        PrivilegedHardware.EnsureRegistered();
        return true;
    }

    private static bool UninstallPrivilegedTasks(string? _)
    {
        PrivilegedHardware.RemoveRegistered();
        return true;
    }
}
