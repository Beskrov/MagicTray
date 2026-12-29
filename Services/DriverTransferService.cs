using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

namespace MagicTray;

internal sealed record DriverTransferResult(
    bool Succeeded,
    int PackageCount,
    bool RebootRequired,
    string? Error,
    int ColorProfileCount = 0,
    bool Cancelled = false);

/// <summary>
/// Экспорт и импорт сторонних драйверов Windows через pnputil.
///
/// Экспорт выгружает хранилище драйверов целиком во временный каталог и
/// упаковывает его в один zip: это резервная копия, которая переживает
/// переустановку системы, даже если каталоги HONOR к тому времени перестанут
/// отдавать пакеты для модели. Импорт распаковывает такой архив и возвращает
/// пакеты в хранилище с установкой на устройства.
///
/// Обе операции требуют прав администратора, поэтому выполняются не в самом
/// приложении, а в дочернем процессе, поднятом через UAC. Своих окон дочерний
/// процесс не показывает: итог он кладёт в файл, который читает родитель.
/// </summary>
internal static class DriverTransferService
{
    internal const string ExportArgument = "--export-drivers";
    internal const string ImportArgument = "--import-drivers";

    private const string ResultFilePrefix = "magictray-drv-";
    private const string ResultFileSuffix = ".json";

    internal static bool IsSafeResultPath(string? resultPath, string? tempRootOverride = null)
    {
        if (string.IsNullOrWhiteSpace(resultPath))
            return false;
        try
        {
            string fullPath = Path.GetFullPath(resultPath);
            string tempRoot = Path.GetFullPath(tempRootOverride ?? Path.GetTempPath())
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            if (!fullPath.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase))
                return false;
            string name = Path.GetFileName(fullPath);
            string? parentDir = Path.GetDirectoryName(fullPath);
            return name.StartsWith(ResultFilePrefix, StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(ResultFileSuffix, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(parentDir)
                && string.Equals(
                    parentDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar,
                    tempRoot,
                    StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private const int RebootRequiredExitCode = 3010;
    private static int _exportBusy;
    private static int _importBusy;

    internal static bool IsExportBusy => Volatile.Read(ref _exportBusy) != 0;

    internal static void TryDeleteDirectoryBestEffort(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
            TryDeleteDirectory(path);
    }

    internal static Task<DriverTransferResult> ExportAsync(
        string archivePath,
        CancellationToken cancellationToken = default)
        => ExportWithProgressAsync(archivePath, showToastProgress: true, cancellationToken);

    internal static Task<DriverTransferResult> ExportWithProgressAsync(
        string archivePath,
        bool showToastProgress = true,
        CancellationToken cancellationToken = default)
    {
        string toastTitle = L.T("MagicTray — Бэкап драйверов", "MagicTray — Driver Backup", "MagicTray — 驱动备份");
        if (Interlocked.CompareExchange(ref _exportBusy, 1, 0) != 0)
        {
            if (showToastProgress)
            {
                ToastPopup.ShowProgress(
                    toastTitle,
                    L.T("Бэкап драйверов уже выполняется…", "Driver backup is already in progress…", "正在执行驱动备份…"));
            }

            return Task.FromResult(new DriverTransferResult(
                Succeeded: false,
                PackageCount: 0,
                RebootRequired: false,
                Error: L.T("Бэкап драйверов уже выполняется.", "Driver backup is already in progress.", "正在执行驱动备份。"),
                Cancelled: true));
        }

        if (showToastProgress)
        {
            ToastPopup.ShowProgress(
                toastTitle,
                L.T(
                    "Запуск экспорта драйверов (подтвердите UAC при запросе)…",
                    "Starting driver export (approve UAC if prompted)…",
                    "正在启动驱动导出（如弹出 UAC 请确认）…"),
                progressPercent: null);
        }

        return Task.Run(() => ExportWithProgressCore(archivePath, toastTitle, showToastProgress, cancellationToken), cancellationToken);
    }

    private static DriverTransferResult ExportWithProgressCore(
        string archivePath,
        string toastTitle,
        bool showToastProgress,
        CancellationToken cancellationToken)
    {
        var workDir = CreateStagingDirectory("DriverBackup");
        bool pnputilStillRunning = false;
        try
        {
            var pnputilPath = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
            var psi = new ProcessStartInfo(pnputilPath);
            psi.ArgumentList.Add("/export-driver");
            psi.ArgumentList.Add("*");
            psi.ArgumentList.Add(workDir);

            bool isAdmin = ExtendedTools.IsAdmin();
            if (isAdmin)
            {
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                var oemEncoding = AppPaths.GetConsoleOemEncoding();
                psi.StandardOutputEncoding = oemEncoding;
                psi.StandardErrorEncoding = oemEncoding;
            }
            else
            {
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.WindowStyle = ProcessWindowStyle.Hidden;
            }

            AppLog.Info($"Starting driver backup to {archivePath} (admin={isAdmin})");
            Process? proc;
            try
            {
                proc = Process.Start(psi);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                // Пользователь отклонил UAC: жёлтое предупреждение, без [ERROR] в логе.
                AppLog.Info("Driver backup cancelled by user (UAC declined, 1223).");
                if (showToastProgress)
                {
                    ToastPopup.CompleteProgress(
                        toastTitle,
                        L.T(
                            "Экспорт драйверов отменён (запрос UAC отклонён).",
                            "Driver export cancelled (UAC prompt declined).",
                            "驱动导出已取消（已拒绝 UAC 提示）。"),
                        durationMs: 4000,
                        isWarning: true);
                }

                return new DriverTransferResult(false, 0, false, null, Cancelled: true);
            }

            if (proc is null)
            {
                string msg = L.T("Не удалось запустить pnputil.", "Could not start pnputil.", "无法启动 pnputil。");
                AppLog.Error($"Driver backup failed: {msg}");
                if (showToastProgress)
                    ToastPopup.CompleteProgress(toastTitle, msg, durationMs: 5000, isError: true);
                return new DriverTransferResult(false, 0, false, msg);
            }

            string capturedOutput = string.Empty;
            int exitCode;
            var sw = Stopwatch.StartNew();
            using (proc)
            {
                Task<string>? stdoutTask = isAdmin ? proc.StandardOutput.ReadToEndAsync() : null;
                Task<string>? stderrTask = isAdmin ? proc.StandardError.ReadToEndAsync() : null;

                while (!proc.WaitForExit(350))
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        try { proc.Kill(entireProcessTree: true); } catch { }
                        try { pnputilStillRunning = !proc.HasExited; } catch { pnputilStillRunning = true; }
                        if (showToastProgress)
                        {
                            ToastPopup.CompleteProgress(
                                toastTitle,
                                L.T("Экспорт драйверов отменён.", "Driver export cancelled.", "驱动导出已取消。"),
                                durationMs: 3500,
                                isWarning: true);
                        }

                        return new DriverTransferResult(false, 0, false, null, Cancelled: true);
                    }

                    if (showToastProgress)
                    {
                        int curInf = CountInfFilesSafe(workDir);
                        int sec = Math.Max(1, (int)sw.Elapsed.TotalSeconds);
                        string stepText = curInf > 0
                            ? L.T(
                                $"Экспорт драйверов… пакетов: {curInf} ({sec} с)",
                                $"Exporting drivers… packages: {curInf} ({sec}s)",
                                $"正在导出驱动… 已导出：{curInf}（{sec} 秒）")
                            : L.T(
                                $"Экспорт драйверов Windows… ({sec} с)",
                                $"Exporting Windows drivers… ({sec}s)",
                                $"正在导出 Windows 驱动…（{sec} 秒）");
                        ToastPopup.ShowProgress(toastTitle, stepText, progressPercent: null);
                    }
                }

                exitCode = proc.ExitCode;
                if (stdoutTask is not null && stderrTask is not null)
                {
                    try { capturedOutput = stdoutTask.GetAwaiter().GetResult() + stderrTask.GetAwaiter().GetResult(); }
                    catch { }
                }
            }

            int infCount = CountInfFilesSafe(workDir);
            AppLog.Info($"pnputil /export-driver finished: exitCode={exitCode}, packages={infCount}");
            if (infCount == 0)
            {
                string errText = L.T(
                    "Windows не вернула ни одного стороннего драйвера для выгрузки.",
                    "Windows returned no third-party drivers to export.",
                    "Windows 未返回可导出的第三方驱动程序。") + Detail(exitCode, capturedOutput);
                if (exitCode != 0)
                    AppLog.Error($"Driver export produced 0 packages: {errText}");
                if (showToastProgress)
                {
                    ToastPopup.CompleteProgress(
                        toastTitle,
                        errText,
                        durationMs: 4500,
                        isWarning: exitCode == 0,
                        isError: exitCode != 0);
                }

                return new DriverTransferResult(false, 0, false, errText);
            }

            if (showToastProgress)
            {
                ToastPopup.ShowProgress(
                    toastTitle,
                    L.T(
                        $"Экспортировано пакетов: {infCount}. Копирование профилей экрана (ICC)…",
                        $"Exported {infCount} packages. Copying display calibration (ICC)…",
                        $"已导出 {infCount} 个驱动包，正在复制屏幕校色文件…"),
                    progressPercent: 55);
            }

            int colorCount = CopyColorProfiles(Path.Combine(workDir, "Color"));

            var directory = Path.GetDirectoryName(Path.GetFullPath(archivePath));
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            TryDelete(archivePath);

            string[] allFiles = Directory.GetFiles(workDir, "*", SearchOption.AllDirectories);
            using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            {
                long lastToastMs = 0;
                for (int i = 0; i < allFiles.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string entryName = Path.GetRelativePath(workDir, allFiles[i]).Replace('\\', '/');
                    archive.CreateEntryFromFile(allFiles[i], entryName, CompressionLevel.Optimal);

                    if (showToastProgress)
                    {
                        long nowMs = sw.ElapsedMilliseconds;
                        if (nowMs - lastToastMs >= 180 || i == allFiles.Length - 1)
                        {
                            lastToastMs = nowMs;
                            int zipPct = ToastPopup.ComputeProgressPercent(i + 1, allFiles.Length);
                            int barPct = 60 + (zipPct * 39) / 100;
                            ToastPopup.ShowProgress(
                                toastTitle,
                                L.T(
                                    $"Упаковка в ZIP… {zipPct}% ({i + 1} / {allFiles.Length})",
                                    $"Packing ZIP… {zipPct}% ({i + 1} / {allFiles.Length})",
                                    $"正在打包 ZIP… {zipPct}%（{i + 1} / {allFiles.Length}）"),
                                progressPercent: barPct);
                        }
                    }
                }
            }

            AppLog.Info($"Exported {infCount} driver package(s) and {colorCount} color profile(s) to {archivePath}");
            if (showToastProgress)
            {
                ToastPopup.CompleteProgress(
                    toastTitle,
                    L.T(
                        $"Выполнено! Пакетов: {infCount}, ICC: {colorCount}\nСохранено: {archivePath}",
                        $"Done! Packages: {infCount}, ICC: {colorCount}\nSaved to: {archivePath}",
                        $"已完成！驱动包：{infCount}，校色：{colorCount}\n已保存：{archivePath}"),
                    durationMs: 3500);
            }

            return new DriverTransferResult(true, infCount, false, null, ColorProfileCount: colorCount);
        }
        catch (OperationCanceledException)
        {
            TryDelete(archivePath);
            if (showToastProgress)
            {
                ToastPopup.CompleteProgress(
                    toastTitle,
                    L.T("Экспорт драйверов отменён.", "Driver export cancelled.", "驱动导出已取消。"),
                    durationMs: 3500,
                    isWarning: true);
            }

            return new DriverTransferResult(false, 0, false, null, Cancelled: true);
        }
        catch (Exception ex)
        {
            TryDelete(archivePath);
            AppLog.Error("Driver export failed", ex);
            if (showToastProgress)
            {
                ToastPopup.CompleteProgress(
                    toastTitle,
                    L.T($"Ошибка создания бэкапа: {ex.Message}", $"Backup error: {ex.Message}", $"创建备份出错：{ex.Message}"),
                    durationMs: 5000,
                    isError: true);
            }

            return new DriverTransferResult(false, 0, false, ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _exportBusy, 0);
            if (!pnputilStillRunning)
                TryDeleteDirectory(workDir);
        }
    }

    internal static IReadOnlyList<string> CollectColorProfileSourcePaths(
        string sysColorDirectory,
        IEnumerable<string> userProfiles)
    {
        var result = new List<string>();
        var seenFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (Directory.Exists(sysColorDirectory))
        {
            foreach (var file in Directory.GetFiles(sysColorDirectory))
            {
                string name = Path.GetFileName(file);
                if (name.StartsWith("Honor", StringComparison.OrdinalIgnoreCase)
                    || name.Contains("display_factory_calibration", StringComparison.OrdinalIgnoreCase))
                {
                    if (seenFileNames.Add(name))
                        result.Add(file);
                }
            }
        }

        foreach (var entry in userProfiles)
        {
            if (string.IsNullOrWhiteSpace(entry))
                continue;

            string candidate = Path.IsPathRooted(entry)
                ? entry
                : Path.Combine(sysColorDirectory, entry);
            if (!File.Exists(candidate))
                continue;

            string fileName = Path.GetFileName(candidate);
            if (seenFileNames.Add(fileName))
                result.Add(candidate);
        }

        return result;
    }

    internal static int CopyColorProfiles(string colorOutDirectory)
    {
        Directory.CreateDirectory(colorOutDirectory);
        int colorCount = 0;

        try
        {
            string sysColor = Path.Combine(Environment.SystemDirectory, "spool", "drivers", "color");
            var sources = CollectColorProfileSourcePaths(sysColor, ExtendedTools.DisplayColorManager.GetUserProfiles());
            foreach (var src in sources)
            {
                try
                {
                    string dst = Path.Combine(colorOutDirectory, Path.GetFileName(src));
                    File.Copy(src, dst, overwrite: true);
                    colorCount++;
                }
                catch (Exception ex)
                {
                    AppLog.Error($"Could not copy color profile {src}", ex);
                }
            }

            // Если вдруг в системе их нет — докидываем вшитые профили только для совместимой матрицы.
            if (ExtendedTools.DisplayColorManager.IsBuiltInPanelDetected())
            {
                foreach (var name in new[] { "HonorNative.icc", "HonorsRGB.icc", "HonorP3.icc" })
                {
                    string dst = Path.Combine(colorOutDirectory, name);
                    if (!File.Exists(dst) && ExtendedTools.DisplayColorManager.ExtractEmbeddedProfile(name, dst))
                        colorCount++;
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Failed collecting color profiles for driver backup", ex);
        }

        return colorCount;
    }

    private static int CountInfFilesSafe(string workDir)
    {
        try
        {
            return Directory.Exists(workDir)
                ? Directory.GetFiles(workDir, "*.inf", SearchOption.AllDirectories).Length
                : 0;
        }
        catch
        {
            return 0;
        }
    }

    internal static async Task<DriverTransferResult> ImportAsync(
        string sourcePath,
        CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _importBusy, 1, 0) != 0)
        {
            return new DriverTransferResult(
                Succeeded: false,
                PackageCount: 0,
                RebootRequired: false,
                Error: L.T("Импорт драйверов уже выполняется.", "Driver import is already in progress.", "正在执行驱动导入。"),
                Cancelled: true);
        }

        try
        {
            return await RunElevatedAsync(ImportArgument, sourcePath, cancellationToken);
        }
        finally
        {
            Interlocked.Exchange(ref _importBusy, 0);
        }
    }

    private static async Task<DriverTransferResult> RunElevatedAsync(
        string argument,
        string path,
        CancellationToken cancellationToken)
    {
        var executable = Environment.ProcessPath
            ?? throw new InvalidOperationException(L.T(
                "Не удалось определить путь к MagicTray.exe.",
                "Could not determine the path to MagicTray.exe.",
                "无法确定 MagicTray.exe 的路径。"));

        string resultPath = Path.Combine(Path.GetTempPath(), $"{ResultFilePrefix}{Guid.NewGuid():N}{ResultFileSuffix}");
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = true,
            Verb = "runas"
        };
        startInfo.ArgumentList.Add(argument);
        startInfo.ArgumentList.Add(path);
        startInfo.ArgumentList.Add(resultPath);
        if (AppPaths.IsPortable)
            startInfo.ArgumentList.Add(AppPaths.PortableArg);

        AppLog.Info($"Starting elevated driver transfer: {argument} {path}");
        try
        {
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException(L.T(
                    "Не удалось запустить перенос драйверов.",
                    "Could not start the driver transfer.",
                    "无法启动驱动程序传输。"));
            await process.WaitForExitAsync(cancellationToken);
            return ReadResult(resultPath) ?? new DriverTransferResult(false, 0, false, L.T(
                $"Перенос драйверов завершился с кодом {process.ExitCode}.",
                $"The driver transfer exited with code {process.ExitCode}.",
                $"驱动程序传输以代码 {process.ExitCode} 结束。"));
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            // Пользователь отменил запрос UAC — молча выходим.
            throw new OperationCanceledException(cancellationToken);
        }
        finally
        {
            TryDelete(resultPath);
        }
    }

    private static DriverTransferResult? ReadResult(string resultPath)
    {
        try
        {
            if (!File.Exists(resultPath))
                return null;
            using var stream = File.OpenRead(resultPath);
            return JsonSerializer.Deserialize<DriverTransferResult>(stream);
        }
        catch (Exception exception)
        {
            AppLog.Error("Could not read the driver transfer result", exception);
            return null;
        }
        finally
        {
            TryDelete(resultPath);
        }
    }

    internal static bool ShouldFailDriverExport(int exitCode, int exportedPackageCount)
        => exportedPackageCount == 0 || exitCode != 0;

    /// <summary>Дочерний процесс: выгружает хранилище драйверов в архив.</summary>
    internal static int Export(string? archivePath, string? resultPath = null)
    {
        if (string.IsNullOrWhiteSpace(archivePath))
            return 2;

        var staging = CreateStagingDirectory("DriverExport");
        try
        {
            var (exitCode, output) = RunPnpUtil("/export-driver", "*", staging);
            var packages = Directory.GetFiles(staging, "*.inf", SearchOption.AllDirectories).Length;
            if (packages == 0)
                return Fail(L.T(
                    "Windows не вернула ни одного стороннего драйвера для выгрузки.",
                    "Windows returned no third-party drivers to export.",
                    "Windows 未返回可导出的第三方驱动程序。") + Detail(exitCode, output), resultPath);
            if (ShouldFailDriverExport(exitCode, packages))
                return Fail(L.T(
                    $"Выгрузка драйверов завершилась с ошибкой (выгружено {packages}, код {exitCode}) — неполный архив не создан.",
                    $"Driver export failed (exported {packages}, exit code {exitCode}) — incomplete archive was not created.",
                    $"驱动导出失败（已导出 {packages} 个，退出码 {exitCode}）— 未创建不完整的归档。") + Detail(exitCode, output), resultPath);

            int colorCount = CopyColorProfiles(Path.Combine(staging, "Color"));

            var directory = Path.GetDirectoryName(Path.GetFullPath(archivePath));
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            TryDelete(archivePath);
            ZipFile.CreateFromDirectory(staging, archivePath, CompressionLevel.Optimal, includeBaseDirectory: false);
            AppLog.Info($"Exported {packages} driver package(s) and {colorCount} color profile(s) to {archivePath}");
            return Succeed(packages, rebootRequired: false, colorProfiles: colorCount, resultPath: resultPath);
        }
        catch (Exception exception)
        {
            AppLog.Error("Driver export failed", exception);
            return Fail(exception.Message, resultPath);
        }
        finally
        {
            TryDeleteDirectory(staging);
        }
    }

    /// <summary>Дочерний процесс: возвращает драйверы из архива, папки или одного inf.</summary>
    internal static int Import(string? sourcePath, string? resultPath = null)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            return 2;

        string? staging = null;
        try
        {
            string[] arguments;
            int packages;
            if (File.Exists(sourcePath)
                && Path.GetExtension(sourcePath).Equals(".inf", StringComparison.OrdinalIgnoreCase))
            {
                arguments = ["/add-driver", Path.GetFullPath(sourcePath), "/install"];
                packages = 1;
            }
            else
            {
                var directory = sourcePath;
                if (File.Exists(sourcePath))
                {
                    staging = CreateStagingDirectory("DriverImport");
                    ExtractSafely(sourcePath, staging);
                    directory = staging;
                }
                else if (!Directory.Exists(sourcePath))
                {
                    return Fail(L.T(
                        "Файл или папка с драйверами не найдены.",
                        "The driver file or folder was not found.",
                        "未找到驱动程序文件或文件夹。"), resultPath);
                }

                packages = Directory.GetFiles(directory, "*.inf", SearchOption.AllDirectories).Length;
                if (packages == 0)
                    return Fail(L.T(
                        "В выбранном источнике нет файлов драйверов (*.inf).",
                        "The selected source contains no driver files (*.inf).",
                        "所选来源中没有驱动程序文件 (*.inf)。"), resultPath);
                arguments = ["/add-driver", Path.Combine(Path.GetFullPath(directory), "*.inf"), "/subdirs", "/install"];
            }

            var (exitCode, output) = RunPnpUtil(arguments);
            var rebootRequired = exitCode == RebootRequiredExitCode;
            if (exitCode != 0 && !rebootRequired)
                return Fail(L.T(
                    "Windows отклонила установку драйверов.",
                    "Windows rejected the driver installation.",
                    "Windows 拒绝了驱动程序安装。") + Detail(exitCode, output), resultPath);

            AppLog.Info($"Imported {packages} driver package(s) from {sourcePath}");
            return Succeed(packages, rebootRequired, resultPath: resultPath);
        }
        catch (Exception exception)
        {
            AppLog.Error("Driver import failed", exception);
            return Fail(exception.Message, resultPath);
        }
        finally
        {
            if (staging is not null)
                TryDeleteDirectory(staging);
        }
    }

    private static (int ExitCode, string Output) RunPnpUtil(params string[] arguments)
    {
        var oemEncoding = AppPaths.GetConsoleOemEncoding();
        var startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "pnputil.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = oemEncoding,
            StandardErrorEncoding = oemEncoding
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        AppLog.Info($"Running pnputil {string.Join(' ', arguments)}");
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException(L.T(
                "Не удалось запустить pnputil.",
                "Could not start pnputil.",
                "无法启动 pnputil。"));
        // Оба потока читаются до ожидания выхода: полное хранилище драйверов
        // даёт вывод больше буфера канала, и процесс встал бы на записи.
        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        AppLog.Info($"pnputil finished with code {process.ExitCode}");
        return (process.ExitCode, standardOutput.Result + standardError.Result);
    }

    // Хвост вывода pnputil объясняет отказ лучше, чем код возврата, но целиком
    // в сообщение не помещается.
    private static string Detail(int exitCode, string output)
    {
        var detail = string.Join(' ', output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .TakeLast(3));
        return string.IsNullOrWhiteSpace(detail)
            ? $" (pnputil: {exitCode})"
            : $" (pnputil: {exitCode}) {detail}";
    }

    private static int Succeed(int packages, bool rebootRequired, int colorProfiles = 0, string? resultPath = null)
        => WriteResult(new DriverTransferResult(true, packages, rebootRequired, null, colorProfiles), resultPath) ? 0 : 1;

    private static int Fail(string error, string? resultPath = null)
    {
        AppLog.Error($"Driver transfer failed: {error}");
        WriteResult(new DriverTransferResult(false, 0, false, error), resultPath);
        return 1;
    }

    private static bool WriteResult(DriverTransferResult result, string? resultPath)
    {
        if (string.IsNullOrWhiteSpace(resultPath))
            return true;
        if (!IsSafeResultPath(resultPath))
        {
            AppLog.Error("Driver transfer result path rejected as unsafe.");
            return false;
        }
        try
        {
            string fullPath = Path.GetFullPath(resultPath);
            using var stream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            JsonSerializer.Serialize(stream, result);
            return true;
        }
        catch (Exception exception)
        {
            AppLog.Error("Could not write the driver transfer result", exception);
            return false;
        }
    }

    private static string CreateStagingDirectory(string name)
    {
        var path = Path.Combine(Path.GetTempPath(), "MagicTray", $"{name}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void ExtractSafely(string archivePath, string destinationDirectory)
    {
        var destinationRoot = Path.GetFullPath(destinationDirectory) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(archivePath);
        long totalBytes = 0;
        foreach (var entry in archive.Entries)
            totalBytes += Math.Max(0, entry.Length);

        try
        {
            string? driveRoot = Path.GetPathRoot(destinationRoot);
            if (!string.IsNullOrWhiteSpace(driveRoot))
            {
                var di = new DriveInfo(driveRoot);
                const long headroomBytes = 64L * 1024L * 1024L;
                if (di.IsReady && di.AvailableFreeSpace < totalBytes + headroomBytes)
                    throw new IOException(L.T(
                        "Недостаточно свободного места для распаковки архива драйверов.",
                        "Insufficient free disk space to extract the driver archive.",
                        "磁盘可用空间不足，无法解压驱动存档。"));
            }
        }
        catch (IOException)
        {
            throw;
        }
        catch { }

        foreach (var entry in archive.Entries)
        {
            var destinationPath = Path.GetFullPath(Path.Combine(destinationDirectory, entry.FullName));
            if (!destinationPath.StartsWith(destinationRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(L.T(
                    "Архив драйверов содержит небезопасный путь.",
                    "The driver archive contains an unsafe path.",
                    "驱动程序存档包含不安全的路径。"));
            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destinationPath);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            entry.ExtractToFile(destinationPath, overwrite: true);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) { AppLog.Error($"Could not delete {path}", exception); }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception exception) { AppLog.Error($"Could not delete {path}", exception); }
    }
}
