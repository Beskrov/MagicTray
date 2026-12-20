// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Runtime.InteropServices;

namespace MagicTray;

/// <summary>
/// Tracks whether the current process belongs to the active physical console session
/// so disconnected background user sessions do not interfere with hardware events.
/// </summary>
internal static class SessionContext
{
    private const uint InvalidSessionId = 0xFFFFFFFF;

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentProcessId();

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ProcessIdToSessionId(uint dwProcessId, out uint pSessionId);

    internal static Func<bool>? IsActiveConsoleSessionOverrideForTest { get; set; }

    internal static bool IsActiveConsoleSession()
    {
        if (IsActiveConsoleSessionOverrideForTest is { } testOverride)
            return testOverride();

        try
        {
            uint activeId = WTSGetActiveConsoleSessionId();
            if (activeId == InvalidSessionId)
                return false;

            if (!ProcessIdToSessionId(GetCurrentProcessId(), out uint mySessionId))
                return true;

            return IsMatchingConsoleSession(mySessionId, activeId);
        }
        catch
        {
            return true;
        }
    }

    internal static bool IsMatchingConsoleSession(uint processSessionId, uint activeConsoleSessionId)
        => activeConsoleSessionId != InvalidSessionId && processSessionId == activeConsoleSessionId;
}
