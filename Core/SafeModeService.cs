using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Безопасный режим и отслеживание аварийных завершений:
/// если предыдущий запуск MagicTray завершился сбоем (или завис при активных
/// экспериментальных функциях), при следующем старте предлагает запуститься
/// в безопасном режиме, временно отключающем все экспериментальные модули.
/// </summary>
internal static class SafeModeService
{
    internal const string SafeModeArg = "--safe-mode";

    internal static volatile bool IsSafeMode;
    internal static volatile bool IsShiftSafeStartup;
    private static volatile bool _crashRecorded;
    private static bool _hooksInstalled;

    private const int VkShift = 0x10;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    internal static bool ResolveShiftSafeStartup(bool shiftPressed, bool isSafeMode)
        => shiftPressed && !isSafeMode;

    internal static bool ShouldClearCrashFlagsOnShutdown(bool crashRecordedInCurrentSession)
        => !crashRecordedInCurrentSession;

    internal static bool ResolveShouldOfferSafeMode(
        bool lastCrashDetected,
        bool previousSessionInProgress,
        bool anyExperimentalEnabled,
        bool forceSafeModeArg,
        bool isPortable = false)
    {
        if (forceSafeModeArg || isPortable)
            return false;
        return lastCrashDetected || (previousSessionInProgress && anyExperimentalEnabled);
    }

    internal static void InitializeForTrayStartup(string[] args)
    {
        _crashRecorded = false;

        bool forceSafe = args.Any(a => string.Equals(a, SafeModeArg, StringComparison.OrdinalIgnoreCase));
        if (forceSafe)
        {
            IsSafeMode = true;
            HardwareSettings.LastCrashDetected = false;
            HardwareSettings.LastCrashSummary = null;
        }
        else
        {
            bool crash = HardwareSettings.LastCrashDetected;
            bool unclean = HardwareSettings.SessionInProgress;
            bool expActive = HardwareSettings.HasAnyExperimentalFeatureEnabled();
            if (ResolveShouldOfferSafeMode(crash, unclean, expActive, forceSafeModeArg: false, isPortable: AppPaths.IsPortable))
            {
                string? detail = HardwareSettings.LastCrashSummary;
                string detailBlock = string.IsNullOrWhiteSpace(detail)
                    ? string.Empty
                    : $"\n\n({detail})";
                string prompt = L.T(
                    $"Предыдущий запуск MagicTray завершился аварийно{detailBlock}\n\n" +
                    "Запустить сейчас в безопасном режиме (отключив раздел «Экспериментальное»)?\n" +
                    "Вы сможете позже проверить и отключить проблемную настройку в разделе «Сервис → Экспериментальное».",
                    $"The previous MagicTray session ended unexpectedly{detailBlock}\n\n" +
                    "Start in Safe Mode now (Experimental features suspended)?\n" +
                    "You can adjust toggles later in Tools → Experimental.",
                    $"上次 MagicTray 异常退出{detailBlock}\n\n" +
                    "是否立即以安全模式启动（暂时禁用所有实验性功能）？\n" +
                    "之后可在“工具与维护 → 实验性功能”中调整设置。");

                var res = MessageBox.Show(
                    prompt,
                    L.T("MagicTray — Безопасный режим", "MagicTray — Safe Mode", "MagicTray — 安全模式"),
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning);

                IsSafeMode = res == DialogResult.Yes;
            }
            HardwareSettings.LastCrashDetected = false;
            HardwareSettings.LastCrashSummary = null;
        }

        HardwareSettings.SessionInProgress = true;
        bool shiftHeld = false;
        try { shiftHeld = (GetAsyncKeyState(VkShift) & 0x8000) != 0; } catch { }
        IsShiftSafeStartup = ResolveShiftSafeStartup(shiftHeld, IsSafeMode);
        InstallHooks();
        if (IsSafeMode)
            AppLog.Info("MagicTray started in Safe Mode (risky experimental features suspended).");
        else if (IsShiftSafeStartup)
            AppLog.Info("MagicTray started with Shift held: startup GPU OC, clock limit, dGPU disable, and auto-scenarios skipped.");
    }

    internal static void MarkCleanShutdown()
    {
        try
        {
            HardwareSettings.SessionInProgress = false;
            if (ShouldClearCrashFlagsOnShutdown(_crashRecorded))
            {
                HardwareSettings.LastCrashDetected = false;
                HardwareSettings.LastCrashSummary = null;
            }
        }
        catch
        {
        }
    }

    internal static void RecordCrash(Exception? exception)
    {
        try
        {
            _crashRecorded = true;
            if (exception is not null)
                AppLog.Error("Unhandled crash recorded for Safe Mode recovery", exception);
            HardwareSettings.LastCrashDetected = true;
            HardwareSettings.LastCrashSummary = exception is null
                ? "Unexpected termination"
                : $"{exception.GetType().Name}: {exception.Message}".Trim();
            HardwareSettings.SessionInProgress = false;
        }
        catch
        {
        }
    }

    internal static void RestartWithMode(bool safeMode, Action exitCurrent)
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                return;

            string args = safeMode
                ? $"--restart-after {Environment.ProcessId} {SafeModeArg}"
                : $"--restart-after {Environment.ProcessId}";
            args = AppPaths.AppendPortableArg(args);
            Process.Start(new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false
            });
            MarkCleanShutdown();
            exitCurrent();
        }
        catch (Exception ex)
        {
            AppLog.Error("SafeModeService.RestartWithMode failed", ex);
        }
    }

    internal static void HandleUnobservedTaskException(
        UnobservedTaskExceptionEventArgs e,
        Action<string, Exception>? logError = null)
    {
        try
        {
            (logError ?? AppLog.Error)("Unobserved background task exception", e.Exception);
        }
        catch
        {
        }
        e.SetObserved();
    }

    private static void InstallHooks()
    {
        if (_hooksInstalled)
            return;
        _hooksInstalled = true;

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            RecordCrash(e.Exception);
            MessageBox.Show(
                L.T(
                    $"В MagicTray произошла ошибка: {e.Exception.Message}\n\nПриложение будет закрыто; при следующем запуске будет предложен безопасный режим.",
                    $"MagicTray encountered an error: {e.Exception.Message}\n\nThe app will close and offer Safe Mode on next launch.",
                    $"MagicTray 发生错误：{e.Exception.Message}\n\n程序将关闭，并在下次启动时提供安全模式。"),
                "MagicTray",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            try { Application.ExitThread(); } catch { Environment.Exit(1); }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            RecordCrash(e.ExceptionObject as Exception);
        };
        TaskScheduler.UnobservedTaskException += (_, e) => HandleUnobservedTaskException(e);
        SystemEvents.SessionEnding += (_, _) => MarkCleanShutdown();
        Application.ApplicationExit += (_, _) => MarkCleanShutdown();
    }
}
