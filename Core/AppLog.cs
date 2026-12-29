namespace MagicTray;

internal static class AppLog
{
    private const long MaxFileSize = 1024 * 1024;
    internal const int MaxLinesPerMinute = 120;
    internal const int MaxLineLength = 4000;
    private const long RateWindowMilliseconds = 60_000;
    private const string TruncationSuffix = "… [truncated]";

    private static readonly object SyncRoot = new();
    private static bool _directoryCreated;
    private static Func<long> _tickProvider = () => Environment.TickCount64;
    private static long _windowStartMs = long.MinValue;
    private static int _linesInWindow;
    private static int _droppedInWindow;
    private static bool _dropNoticeWritten;

    internal static string FilePath { get; private set; } = AppPaths.GetDataFile("MagicTray.log");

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

    internal static void ResetRateLimitForTests(Func<long>? tickProvider = null)
    {
        lock (SyncRoot)
        {
            _tickProvider = tickProvider ?? (() => Environment.TickCount64);
            _windowStartMs = long.MinValue;
            _linesInWindow = 0;
            _droppedInWindow = 0;
            _dropNoticeWritten = false;
        }
    }

    internal static string TruncatePayload(string payload)
    {
        if (payload.Length <= MaxLineLength)
            return payload;
        return payload[..(MaxLineLength - TruncationSuffix.Length)] + TruncationSuffix;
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

                long now = _tickProvider();
                if (_windowStartMs == long.MinValue)
                {
                    _windowStartMs = now;
                }
                else if (now - _windowStartMs >= RateWindowMilliseconds)
                {
                    if (_droppedInWindow > 0)
                    {
                        File.AppendAllText(
                            FilePath,
                            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [WARN] Log rate limit: {_droppedInWindow} message(s) dropped in the last minute{Environment.NewLine}");
                    }
                    _windowStartMs = now;
                    _linesInWindow = 0;
                    _droppedInWindow = 0;
                    _dropNoticeWritten = false;
                }

                if (_linesInWindow >= MaxLinesPerMinute)
                {
                    _droppedInWindow++;
                    if (!_dropNoticeWritten)
                    {
                        _dropNoticeWritten = true;
                        File.AppendAllText(
                            FilePath,
                            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [WARN] Log rate limit reached ({MaxLinesPerMinute} lines/min); suppressing further lines until next minute{Environment.NewLine}");
                    }
                    return;
                }

                _linesInWindow++;
                var rawPayload = exception is null ? message : $"{message} | {exception}";
                var payload = TruncatePayload(rawPayload);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {payload}{Environment.NewLine}");
            }
        }
        catch
        {
        }
    }
}
