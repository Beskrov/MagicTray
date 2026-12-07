namespace MagicTray;

internal static class AppLog
{
    private const long MaxFileSize = 1024 * 1024;
    private static readonly object SyncRoot = new();
    private static bool _directoryCreated;

    internal static string FilePath { get; private set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MagicTray",
        "MagicTray.log");

    internal static void SetLogFilePathForTests(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        lock (SyncRoot)
        {
            FilePath = path;
            _directoryCreated = false;
        }
    }

    internal static void Info(string message) => Write("INFO", message, null);

    internal static void Error(string message, Exception? exception = null)
        => Write("ERROR", message, exception);

    private static void Write(string level, string message, Exception? exception)
    {
        try
        {
            lock (SyncRoot)
            {
                if (!_directoryCreated)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    _directoryCreated = true;
                }

                var file = new FileInfo(FilePath);
                // Переполненный журнал уезжает в .1: при разборе проблемы
                // предыдущие записи обычно и есть самые интересные.
                if (file.Exists && file.Length > MaxFileSize)
                    file.MoveTo(FilePath + ".1", overwrite: true);

                var details = exception is null ? string.Empty : $" | {exception}";
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{details}{Environment.NewLine}");
            }
        }
        catch
        {
        }
    }
}
