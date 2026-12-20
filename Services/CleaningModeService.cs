// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Drawing;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Manages temporary keyboard and screen cleaning mode with guaranteed hook release on exit.
/// Implements IMagicTrayModule so it uses zero timers and zero hooks when stopped.
/// </summary>
internal sealed class CleaningModeService : IMagicTrayModule
{
    internal const int DefaultAutoTimeoutSeconds = 30;
    internal const int HoldEscMilliseconds = 2500;

    private readonly List<CleaningCurtainForm> _curtains = [];
    private readonly Action<string>? _notify;
    private bool _running;
    private bool _disposed;

    public string ModuleId => "cleaning_mode";
    public bool IsRunning => _running;

    internal CleaningModeService(Action<string>? notify = null)
    {
        _notify = notify;
    }

    public void Start()
    {
        if (_disposed || _running)
            return;

        _running = true;
        try
        {
            CentralKeyboardHook.SetCleaningLockActive(true);
            foreach (var screen in Screen.AllScreens)
            {
                var curtain = new CleaningCurtainForm(screen.Bounds, DefaultAutoTimeoutSeconds, HoldEscMilliseconds, Stop);
                _curtains.Add(curtain);
                curtain.Show();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("CleaningModeService.Start failed", ex);
            Stop();
        }
    }

    public void Stop()
    {
        bool wasRunning = _running;
        _running = false;
        try
        {
            CentralKeyboardHook.SetCleaningLockActive(false);
        }
        finally
        {
            UnloadContent();
        }

        if (wasRunning)
        {
            _notify?.Invoke(L.T(
                "Режим протирки завершён — клавиатура разблокирована.",
                "Cleaning mode ended — keyboard unlocked.",
                "清洁模式已结束 — 键盘已解锁。"));
        }
    }

    public void UnloadContent()
    {
        var snapshot = _curtains.ToArray();
        _curtains.Clear();
        foreach (var f in snapshot)
        {
            try
            {
                if (!f.IsDisposed)
                {
                    f.Close();
                    f.Dispose();
                }
            }
            catch { }
        }
        if (snapshot.Length > 0)
            ProcessEfficiency.TrimWorkingSet();
    }

    internal void Toggle()
    {
        if (_running) Stop();
        else Start();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
    }
}
