using System.Diagnostics;

namespace MagicTray;

/// <summary>
/// Единый резолвер каталога данных текущего пользователя (%LOCALAPPDATA%\MagicTray)
/// либо локальной portable-папки рядом с exe (--portable или файл MagicTray.portable).
/// </summary>
internal static class AppPaths
{
    internal const string PortableArg = "--portable";
    internal const string PortableMarkerFileName = "MagicTray.portable";

    private static string? _resolvedDataDir;
    private static bool _isPortable;

    internal static bool IsPortable
    {
        get
        {
            EnsureInitialized();
            return _isPortable;
        }
    }

    internal static string DataDir
    {
        get
        {
            EnsureInitialized();
            return _resolvedDataDir!;
        }
    }

    internal static void Initialize(string[]? args)
    {
        string exePath = Environment.ProcessPath ?? AppContext.BaseDirectory;
        string exeDir = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
        bool hasArg = args is not null && args.Any(a => string.Equals(a, PortableArg, StringComparison.OrdinalIgnoreCase));
        bool hasMarker = !string.IsNullOrWhiteSpace(exeDir) && File.Exists(Path.Combine(exeDir, PortableMarkerFileName));
        _isPortable = hasArg || hasMarker;
        _resolvedDataDir = ResolveDataDir(
            _isPortable,
            exeDir,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    }

    internal static string ResolveDataDir(bool portable, string exeDir, string localAppData)
    {
        if (portable && !string.IsNullOrWhiteSpace(exeDir))
            return Path.Combine(exeDir, "Data");

        string baseLocal = string.IsNullOrWhiteSpace(localAppData)
            ? AppContext.BaseDirectory
            : localAppData;
        return Path.Combine(baseLocal, "MagicTray");
    }

    internal static string GetDataFile(string fileName) => Path.Combine(DataDir, fileName);

    /// <summary>
    /// Rejects bare relative paths in elevated or CLI modes so caller cwd cannot redirect file access.
    /// </summary>
    internal static bool TryResolveRootedCliPath(string? rawPath, out string? fullPath)
    {
        fullPath = null;
        if (string.IsNullOrWhiteSpace(rawPath))
            return false;

        string trimmed = rawPath.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(trimmed))
            return false;

        try
        {
            fullPath = Path.GetFullPath(trimmed);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static string AppendPortableArg(string? args)
    {
        string baseArgs = args?.Trim() ?? string.Empty;
        if (!IsPortable)
            return baseArgs;

        if (baseArgs.Contains(PortableArg, StringComparison.OrdinalIgnoreCase))
            return baseArgs;

        return string.IsNullOrEmpty(baseArgs)
            ? PortableArg
            : $"{baseArgs} {PortableArg}";
    }

    private static void EnsureInitialized()
    {
        if (_resolvedDataDir is null)
            Initialize(null);
    }
}
