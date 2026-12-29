using System.Text;

namespace MagicTray;

/// <summary>
/// Безопасная атомарная запись и чтение JSON-конфигов с автоматическим
/// резервным откатом на файл .bak при сбое или повреждении основного файла.
/// </summary>
internal static class AtomicFileWriter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    internal static string GetBackupPath(string path) => path + ".bak";

    internal static void DeleteWithBackup(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;
        string fullPath = Path.GetFullPath(path);
        string bakPath = GetBackupPath(fullPath);
        try { if (File.Exists(fullPath)) File.Delete(fullPath); } catch { }
        try { if (File.Exists(bakPath)) File.Delete(bakPath); } catch { }
    }

    internal static void WriteAllTextAtomic(string path, string content)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Target path cannot be empty.", nameof(path));

        string fullPath = Path.GetFullPath(path);
        string? dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);

        string tmpPath = $"{fullPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        string bakPath = GetBackupPath(fullPath);

        const int maxAttempts = 3;
        try
        {
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                try
                {
                    using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                    using (var sw = new StreamWriter(fs, Utf8NoBom))
                    {
                        sw.Write(content);
                        sw.Flush();
                        fs.Flush(flushToDisk: true);
                    }
                    break;
                }
                catch (IOException) when (attempt + 1 < maxAttempts)
                {
                    try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                    Thread.Sleep(35 * (attempt + 1));
                }
            }

            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                try
                {
                    if (File.Exists(fullPath))
                        File.Replace(tmpPath, fullPath, bakPath, ignoreMetadataErrors: true);
                    else
                        File.Move(tmpPath, fullPath, overwrite: true);
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt + 1 < maxAttempts)
                {
                    Thread.Sleep(40 * (attempt + 1));
                }
            }
        }
        catch
        {
            try
            {
                if (File.Exists(tmpPath))
                    File.Delete(tmpPath);
            }
            catch
            {
            }
            throw;
        }
    }

    internal static string? ReadAllTextWithBackupFallback(string path, Func<string, bool>? validator = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        string fullPath = Path.GetFullPath(path);
        string bakPath = GetBackupPath(fullPath);

        if (TryReadValid(fullPath, validator, out string? primary))
            return primary;

        if (TryReadValid(bakPath, validator, out string? backup))
        {
            AppLog.Info($"Recovered configuration '{Path.GetFileName(fullPath)}' from backup '.bak'.");
            return backup;
        }

        return null;
    }

    private static bool TryReadValid(string candidatePath, Func<string, bool>? validator, out string? content)
    {
        content = null;
        try
        {
            if (!File.Exists(candidatePath))
                return false;

            string text = File.ReadAllText(candidatePath, Utf8NoBom);
            if (validator is not null && !validator(text))
                return false;

            content = text;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
