// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

namespace MagicTray;

/// <summary>
/// Unified lifecycle contract for optional or background MagicTray modules.
/// A stopped module must hold no active timers, global hooks, or subscriptions.
/// </summary>
internal interface IMagicTrayModule : IDisposable
{
    string ModuleId { get; }
    bool IsRunning { get; }
    void Start();
    void Stop();
    void UnloadContent();
}
