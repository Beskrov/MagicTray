using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Переключатель пространственного звука Honor / Awinic APO (Стерео ↔ Пространственный).
/// Автоматически скрывается, если в системе не установлен совместимый аудиодрайвер.
/// </summary>
internal static class SpatialAudioController
{
    private const string HonorApoPath = @"SOFTWARE\HonorAPO";
    private const string HonorApoValue = "HonorAlgoMode";
    private const string AwinicApoPath = @"SOFTWARE\AwinicAPO\mode";
    private const string AwinicApoValue = "mode";

    private const int SpatialModeValue = 11;
    private const int StereoModeValue = 1;

    private const long DetectCacheTtlMs = 60_000;
    private static readonly Lock CacheGate = new();
    private static (string Path, string ValueName)? _cachedKey;
    private static bool _hasCachedKey;
    private static long _cachedKeyTick;

    private static (string Path, string ValueName)? DetectKey(bool bypassCache = false)
    {
        long now = Environment.TickCount64;
        lock (CacheGate)
        {
            if (!bypassCache && _hasCachedKey && (now - _cachedKeyTick) < DetectCacheTtlMs)
                return _cachedKey;
        }

        (string Path, string ValueName)? found = null;
        try
        {
            using var honor = Registry.LocalMachine.OpenSubKey(HonorApoPath);
            if (honor is not null)
                found = (HonorApoPath, HonorApoValue);
            else
            {
                using var awinic = Registry.LocalMachine.OpenSubKey(AwinicApoPath);
                if (awinic is not null)
                    found = (AwinicApoPath, AwinicApoValue);
            }
        }
        catch { }

        lock (CacheGate)
        {
            _cachedKey = found;
            _hasCachedKey = true;
            _cachedKeyTick = now;
        }
        return found;
    }

    internal static void WarmupCache()
    {
        try { _ = DetectKey(bypassCache: true); }
        catch { }
    }

    internal static bool IsSupported() => DetectKey().HasValue;

    internal static bool IsSpatialEnabled()
    {
        var target = DetectKey();
        if (!target.HasValue) return false;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(target.Value.Path);
            return Convert.ToInt32(key?.GetValue(target.Value.ValueName, StereoModeValue)) == SpatialModeValue;
        }
        catch { return false; }
    }

    internal static void SetSpatialEnabled(bool spatial)
    {
        var target = DetectKey()
            ?? throw new InvalidOperationException(L.T(
                "Аудиодрайвер Honor APO не обнаружен.",
                "Honor APO audio driver not found.",
                "未检测到 Honor APO 音频驱动程序。"));

        using var key = Registry.LocalMachine.OpenSubKey(target.Path, writable: true)
            ?? throw new UnauthorizedAccessException(L.T(
                "Для переключения пространственного звука требуются права администратора.",
                "Administrator privileges are required to toggle spatial audio.",
                "切换空间音频需要管理员权限。"));

        key.SetValue(target.ValueName, spatial ? SpatialModeValue : StereoModeValue, RegistryValueKind.DWord);
    }
}
