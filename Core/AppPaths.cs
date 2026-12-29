using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace MagicTray;

/// <summary>
/// Единый резолвер каталога данных текущего пользователя (%LOCALAPPDATA%\MagicTray)
/// либо локальной portable-папки рядом с exe (--portable или файл MagicTray.portable).
/// </summary>
internal static class AppPaths
{
    internal const string PortableArg = "--portable";
    internal const string PortableMarkerFileName = "MagicTray.portable";
    internal static readonly Guid FolderIdScreenshots = new("B7BEDE81-DF94-4682-A7D8-57A52620B86F");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    private static int _codePagesRegistered;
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

    internal static Encoding GetConsoleOemEncoding()
    {
        if (Interlocked.Exchange(ref _codePagesRegistered, 1) == 0)
        {
            try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }
        }

        try
        {
            uint cp = GetOEMCP();
            if (cp > 0)
                return Encoding.GetEncoding((int)cp);
        }
        catch
        {
        }

        return Encoding.UTF8;
    }

    internal static string? TryGetKnownScreenshotsFolder()
    {
        IntPtr pPath = IntPtr.Zero;
        try
        {
            Guid guid = FolderIdScreenshots;
            if (SHGetKnownFolderPath(ref guid, 0, IntPtr.Zero, out pPath) == 0 && pPath != IntPtr.Zero)
            {
                string? known = Marshal.PtrToStringUni(pPath);
                if (!string.IsNullOrWhiteSpace(known))
                    return known;
            }
        }
        catch
        {
        }
        finally
        {
            if (pPath != IntPtr.Zero)
                Marshal.FreeCoTaskMem(pPath);
        }
        return null;
    }

    internal static string ResolveScreenshotsDirectory(
        string? customOverride,
        Func<string?> knownFolderResolver,
        Func<string?> picturesFolderResolver,
        Func<string?> desktopFolderResolver)
    {
        if (!string.IsNullOrWhiteSpace(customOverride))
            return customOverride.Trim();

        string? known = knownFolderResolver();
        if (!string.IsNullOrWhiteSpace(known))
            return known;

        string? baseDir = picturesFolderResolver();
        if (string.IsNullOrWhiteSpace(baseDir))
            baseDir = desktopFolderResolver();
        if (string.IsNullOrWhiteSpace(baseDir))
            baseDir = AppContext.BaseDirectory;
        return Path.Combine(baseDir, "Screenshots");
    }

    internal static string GetDefaultScreenshotsDirectory(string? customOverride = null)
        => ResolveScreenshotsDirectory(
            customOverride,
            TryGetKnownScreenshotsFolder,
            () => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            () => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));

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
