using System.Buffers;
using System.IO.Compression;
using System.Globalization;
using System.Management;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MagicTray;

internal sealed record DriverComponent(
    int Id,
    string Name,
    string DisplayName,
    string CurrentVersion,
    string PackageType,
    string? DeviceName = null,
    string? AppName = null,
    string? Provider = null,
    string? DeviceId = null);

internal sealed record DriverUpdate(
    DriverComponent Component,
    string Version,
    string VersionId,
    string DownloadBaseUrl,
    long Size,
    string? Sha256,
    string? ReleaseDate = null,
    bool IsUpdate = true,
    string? PackageTitle = null,
    bool IsServiceRelease = false);

internal sealed record DriverCheckResult(
    IReadOnlyList<DriverComponent> Components,
    IReadOnlyList<DriverUpdate> Updates,
    IReadOnlyDictionary<int, string> AvailableVersions,
    bool IsComplete = true,
    bool CatalogMatched = true,
    string? MatchedCatalogDescription = null,
    string? FailureDetails = null);

internal sealed partial class DriverUpdateService
{
    private const string HotaPathSuffix =
        "/hid_and_common/v2/CheckEx.action?latest=true&verType=true&defenceHijack=true";
    private const string CheckUrl = "https://update.platform.hihonorcloud.com" + HotaPathSuffix;
    private const string HuaweiRuHost = "https://update-drru.platform.dbankcloud.ru";
    private const string HuaweiEuHost = "https://update-dre.platform.hicloud.com";
    private const string HuaweiGlobalHost = "https://update-dra.platform.hicloud.com";
    private const string HuaweiCnHost = "https://update-drcn.platform.hicloud.com";
    private const string LaptopProductId = "CMCG10000120";
    private const int SupportRequestConcurrency = 6;

    internal static IReadOnlyList<string> ResolvePlatformCheckUrls(
        LaptopVendor vendor,
        string? cVersion = null,
        string? uiCultureName = null)
    {
        if (vendor != LaptopVendor.Huawei)
            return [CheckUrl];

        string[] orderedHosts;
        if (string.Equals(cVersion?.Trim(), "C001", StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(uiCultureName)
                && uiCultureName.StartsWith("zh", StringComparison.OrdinalIgnoreCase)))
        {
            orderedHosts = [HuaweiCnHost, HuaweiEuHost, HuaweiGlobalHost, HuaweiRuHost];
        }
        else if (string.Equals(cVersion?.Trim(), "C10", StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(uiCultureName)
                && uiCultureName.StartsWith("ru", StringComparison.OrdinalIgnoreCase)))
        {
            orderedHosts = [HuaweiRuHost, HuaweiEuHost, HuaweiGlobalHost, HuaweiCnHost];
        }
        else
        {
            orderedHosts = [HuaweiEuHost, HuaweiGlobalHost, HuaweiRuHost, HuaweiCnHost];
        }

        return orderedHosts.Select(h => h + HotaPathSuffix).ToArray();
    }

    private static bool MatchesHostOrSubdomain(string host, string domain)
        => host.Equals(domain, StringComparison.OrdinalIgnoreCase)
        || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    internal static bool IsOfficialDownloadHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;

        string trimmed = host.Trim();
        return MatchesHostOrSubdomain(trimmed, "service.hihonor.com")
            || MatchesHostOrSubdomain(trimmed, "honor.com")
            || MatchesHostOrSubdomain(trimmed, "hihonorcloud.com")
            || MatchesHostOrSubdomain(trimmed, "hihonorcdn.com")
            || MatchesHostOrSubdomain(trimmed, "huawei.com")
            || MatchesHostOrSubdomain(trimmed, "hicloud.com")
            || MatchesHostOrSubdomain(trimmed, "dbankcloud.com")
            || MatchesHostOrSubdomain(trimmed, "dbankcloud.ru")
            || MatchesHostOrSubdomain(trimmed, "dbankcloud.cn")
            || MatchesHostOrSubdomain(trimmed, "dbankcdn.com")
            || MatchesHostOrSubdomain(trimmed, "dbankcdn.ru");
    }

    // Сначала пробуем системный HTTP-прокси (корпоративная сеть / активный VPN),
    // а при сетевой ошибке автоматически откатываемся на прямое соединение (UseProxy = false),
    // чтобы «зависший» прокси 127.0.0.1 от закрытого VPN-клиента не ломал проверку и загрузку.
    private static readonly HttpClient Http = CreateHttpClient(useProxy: true);
    private static readonly HttpClient DirectHttp = CreateHttpClient(useProxy: false);

    private static HttpClient CreateHttpClient(bool useProxy) => new(new SocketsHttpHandler
    {
        UseProxy = useProxy,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        PooledConnectionIdleTimeout = TimeSpan.FromSeconds(15),
        // Каталоги HONOR отдают объёмный JSON, а между запросами проходят
        // секунды: сжатие и переиспользование соединений заметно сокращают
        // время проверки.
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2)
    })
    {
        Timeout = TimeSpan.FromMinutes(10)
    };

    internal async Task<DriverCheckResult> CheckAsync(
        CancellationToken cancellationToken = default)
    {
        var installedComponents = await ReadInstalledComponentsAsync(cancellationToken);
        return await CheckAsync(installedComponents, cancellationToken);
    }

    internal async Task<IReadOnlyList<DriverComponent>> ReadInstalledComponentsAsync(
        CancellationToken cancellationToken = default)
        => await Task.Run(ReadInstalledComponents, cancellationToken);

    internal async Task<IReadOnlyList<DriverComponent>> BuildDeviceListAsync(
        CancellationToken cancellationToken = default)
        => await ReadInstalledComponentsAsync(cancellationToken);

    internal async Task<DriverCheckResult> CheckAsync(
        IReadOnlyList<DriverComponent> installedComponents,
        CancellationToken cancellationToken = default)
    {
        var cpuVendor = HardwareCapabilities.Current.CpuVendor;
        var requestComponents = AddMissingCatalogComponents(installedComponents, cpuVendor);
        var serverRequestComponents = requestComponents.Where(component => component.Id > 0).ToList();

        var machine = ReadMachineIdentity(
            hasDiscreteGpu: installedComponents.Any(c => c.Id == 301) || HardwareCapabilities.Current.HasDiscreteNvidiaGpu);
        var dashboard = string.Join(';', serverRequestComponents.Select(component => $"{component.Name}:{component.CurrentVersion}")) + ";";
        var helperVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? string.Empty;
        var request = new
        {
            components = serverRequestComponents.Select(component => new
            {
                AppName = component.AppName ?? component.Name,
                PackageName = component.Name,
                PackageType = component.PackageType,
                PackageVersionCode = component.CurrentVersion,
                PackageVersionName = helperVersion,
                componentID = component.Id.ToString()
            }),
            rules = new
            {
                C_version = machine.CVersion,
                Dashboard = dashboard,
                DashboardFlash = string.Empty,
                DeviceName = machine.DeviceName,
                FirmWare = string.Empty,
                Language = System.Globalization.CultureInfo.CurrentUICulture.Name,
                OS = Environment.OSVersion.VersionString,
                deviceId = string.Empty,
                udid = string.Empty
            }
        };

        var vendor = HardwareCapabilities.Current.Vendor;
        AppLog.Info($"Checking {HardwareCapabilities.Current.VendorBrandName} driver updates for {machine.DeviceName}/{machine.CVersion}; "
            + $"{installedComponents.Count} detected, {serverRequestComponents.Count} requested");
        AppLog.Info($"Installed component versions: {dashboard}");

        var platformUrls = ResolvePlatformCheckUrls(
            vendor,
            machine.CVersion,
            CultureInfo.CurrentUICulture.Name);
        var (apiUpdates, apiVersions) = await CheckPlatformAsync(
            request, serverRequestComponents, platformUrls, cancellationToken);
        var availableApiUpdates = await FilterAvailableDownloadsAsync(apiUpdates, cancellationToken);
        var platformHasMissingDownloads = availableApiUpdates.Count < apiUpdates.Count;
        bool skipHonorCatalog = ShouldSkipSupportCatalog(
            vendor,
            platformHasMissingDownloads,
            serverRequestComponents,
            availableApiUpdates,
            apiVersions);
        var (siteComponents, siteUpdates, siteVersions, siteCheckComplete, siteCatalogMatched, siteMatchedDescription, siteFailureDetails) = skipHonorCatalog
            ? (Array.Empty<DriverComponent>(), Array.Empty<DriverUpdate>(),
                (IReadOnlyDictionary<int, string>)new Dictionary<int, string>(),
                true,
                availableApiUpdates.Count > 0 || apiVersions.Count > 0,
                (string?)null,
                (string?)null)
            : await CheckSupportSiteAsync(machine, serverRequestComponents, cancellationToken);
        var availableSiteUpdates = await FilterAvailableDownloadsAsync(siteUpdates, cancellationToken);
        // When several packages map to the same component, prefer one whose version
        // can be compared with the installed driver at all (and prefer "(Service)"
        // releases for BIOS so factory/retail demo images cannot outrank production BIOS).
        var updates = availableApiUpdates.Concat(availableSiteUpdates)
            .GroupBy(update => update.Component.Id)
            .Select(SelectBestPackageForComponent)
            .ToList();
        var availableVersions = apiVersions.ToDictionary(item => item.Key, item => item.Value);
        foreach (var item in siteVersions)
        {
            if (!availableVersions.TryGetValue(item.Key, out var version)
                || CompareVersions(item.Value, version) > 0)
                availableVersions[item.Key] = item.Value;
        }
        // Для камеры (ID 76) в каталоге одной модели могут быть пакеты разных веток
        // (например 1.5.5279.389 от ArcSoft и 1.0.0.38 от multipinmft) — показываем
        // пользователю именно ту ветку, которую выбрал SelectBestPackageForComponent.
        foreach (var update in updates.Where(u => u.Component.Id == 76 && !string.IsNullOrWhiteSpace(u.Version)))
            availableVersions[76] = update.Version;
        var components = FilterVisibleComponents(requestComponents, siteComponents, updates, availableVersions);
        foreach (var update in updates.Where(update => update.IsUpdate))
        {
            AppLog.Info($"Update available for {update.Component.Name}: "
                + $"{update.Component.CurrentVersion} -> {update.Version}");
        }
        AppLog.Info($"HONOR driver update check completed; "
            + $"{updates.Count(update => update.IsUpdate)} update(s), "
            + $"{updates.Count} package(s)");
        var catalogMatched = availableApiUpdates.Count > 0 || apiVersions.Count > 0 || siteCatalogMatched;
        bool isComplete = siteCheckComplete || availableApiUpdates.Count > 0 || apiVersions.Count > 0;
        return new DriverCheckResult(components, updates, availableVersions, isComplete, catalogMatched, siteMatchedDescription, isComplete ? null : siteFailureDetails);
    }

    internal static DriverUpdate SelectBestPackageForComponent(IEnumerable<DriverUpdate> candidates)
        => candidates
            .OrderByDescending(update => update.Component.Id == 23 && update.IsServiceRelease)
            .ThenByDescending(update =>
                IsComparableVersion(update.Version, update.Component.CurrentVersion))
            .ThenByDescending(update =>
                update.Component.Id == 76 && HasMatchingMajorMinor(update.Version, update.Component.CurrentVersion))
            .ThenByDescending(update =>
                update.Component.Id == 76 ? (update.ReleaseDate ?? string.Empty) : string.Empty,
                StringComparer.Ordinal)
            .ThenByDescending(update => VersionParts(update.Version), VersionPartComparer.Instance)
            .First();

    private static bool HasMatchingMajorMinor(string candidateVersion, string installedVersion)
    {
        if (string.IsNullOrWhiteSpace(installedVersion) || installedVersion == "0")
            return false;
        var a = VersionParts(candidateVersion);
        var b = VersionParts(installedVersion);
        return a.Length >= 2 && b.Length >= 2 && a[0] == b[0] && a[1] == b[1];
    }

    internal static bool ShouldSkipSupportCatalog(
        LaptopVendor vendor,
        bool platformHasMissingDownloads,
        IReadOnlyList<DriverComponent> serverRequestComponents,
        IReadOnlyList<DriverUpdate> availableApiUpdates,
        IReadOnlyDictionary<int, string> apiVersions)
    {
        if (vendor == LaptopVendor.Huawei)
            return true;
        if (platformHasMissingDownloads)
            return false;
        if (availableApiUpdates.Count == 0 && apiVersions.Count == 0)
            return false;
        if (!serverRequestComponents.Any(component => component.Id == 23))
            return true;

        return apiVersions.ContainsKey(23)
            || availableApiUpdates.Any(update => update.Component.Id == 23);
    }

    internal static string FormatNetworkFailureReason(Exception exception)
    {
        var current = exception is AggregateException agg && agg.InnerException is not null
            ? agg.InnerException
            : exception;

        if (current is OperationCanceledException or TimeoutException)
            return "Timeout";

        for (var walk = current; walk is not null; walk = walk.InnerException)
        {
            if (walk is System.Net.Sockets.SocketException socketEx)
            {
                return socketEx.SocketErrorCode is System.Net.Sockets.SocketError.HostNotFound
                    or System.Net.Sockets.SocketError.TryAgain
                    or System.Net.Sockets.SocketError.NoData
                    ? $"DNS ({socketEx.SocketErrorCode})"
                    : $"Socket ({socketEx.SocketErrorCode})";
            }
            if (walk is System.Security.Authentication.AuthenticationException authEx)
                return $"TLS ({authEx.Message})";
        }

        if (current is HttpRequestException httpEx)
        {
            if (httpEx.StatusCode is { } statusCode)
                return $"HTTP {(int)statusCode} ({statusCode})";
            return $"HTTP ({httpEx.HttpRequestError}): {httpEx.Message}";
        }

        return $"{current.GetType().Name}: {current.Message}";
    }

    private static async Task<IReadOnlyList<DriverUpdate>> FilterAvailableDownloadsAsync(
        IEnumerable<DriverUpdate> updates,
        CancellationToken cancellationToken)
    {
        var groups = updates.GroupBy(update => GetDownloadUrl(update.DownloadBaseUrl))
            .Select(group => (Url: group.Key, Updates: group.ToArray()))
            .ToArray();
        using var requestSlots = new SemaphoreSlim(SupportRequestConcurrency);
        var checks = groups.Select(async group =>
        {
            await requestSlots.WaitAsync(cancellationToken);
            try
            {
                using var response = await ApplicationUpdateService.SendWithProxyFallbackAsync(
                    group.Url,
                    async (client, token) =>
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Head, group.Url);
                        request.Headers.ConnectionClose = true;
                        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                    },
                    Http,
                    DirectHttp,
                    cancellationToken,
                    perAttemptTimeout: TimeSpan.FromSeconds(10));
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                {
                    AppLog.Info($"Ignoring missing driver package: {group.Updates[0].Component.Name} "
                        + $"{group.Updates[0].Version} returned {(int)response.StatusCode}");
                    return Array.Empty<DriverUpdate>();
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                AppLog.Info($"Driver package availability check timed out for {group.Url.Host}");
            }
            catch (Exception exception)
            {
                AppLog.Error($"Driver package availability check failed for {group.Url.Host}", exception);
            }
            finally
            {
                requestSlots.Release();
            }
            return group.Updates;
        });
        return (await Task.WhenAll(checks)).SelectMany(group => group).ToArray();
    }

    private static async Task<(
        IReadOnlyList<DriverUpdate> Updates,
        IReadOnlyDictionary<int, string> AvailableVersions)> CheckPlatformAsync(
        object request,
        IReadOnlyList<DriverComponent> components,
        IReadOnlyList<string> checkUrls,
        CancellationToken cancellationToken)
    {
        foreach (var checkUrl in checkUrls)
        {
            try
            {
                using var response = await ApplicationUpdateService.SendWithProxyFallbackAsync(
                    new Uri(checkUrl),
                    (client, token) => client.PostAsJsonAsync(checkUrl, request, token),
                    Http,
                    DirectHttp,
                    cancellationToken,
                    perAttemptTimeout: TimeSpan.FromSeconds(10));
                response.EnsureSuccessStatusCode();
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                var parsed = ParseUpdates(document.RootElement, components);
                if (parsed.Updates.Count > 0 || parsed.AvailableVersions.Count > 0)
                    return parsed;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                AppLog.Error($"Update platform request timed out for {new Uri(checkUrl).Host} (Timeout 10s)");
            }
            catch (Exception exception)
            {
                AppLog.Error($"Update platform request failed for {new Uri(checkUrl).Host}: {FormatNetworkFailureReason(exception)}", exception);
            }
        }

        return ([], new Dictionary<int, string>());
    }

    internal static (string FileName, string Extension) BuildSuggestedSaveFileInfo(DriverUpdate update)
    {
        var downloadUrl = GetDownloadUrl(update.DownloadBaseUrl);
        var originalPackageName = GetOriginalPackageName(downloadUrl)
            ?? SafeFileName(update.PackageTitle ?? update.Component.DisplayName);
        var extension = Path.GetExtension(downloadUrl.AbsolutePath);
        if (string.IsNullOrWhiteSpace(extension) || extension.Length > 8)
            extension = ".download";
        var saveExtension = extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".download", StringComparison.OrdinalIgnoreCase)
            ? ".exe"
            : extension;
        return (Path.ChangeExtension(originalPackageName, saveExtension), saveExtension);
    }

    internal static string? PromptSavePath(DriverUpdate update, IWin32Window? owner = null)
    {
        var (fileName, saveExtension) = BuildSuggestedSaveFileInfo(update);
        using var dialog = new SaveFileDialog
        {
            Title = L.T("Сохранить драйвер", "Save driver", "保存驱动程序"),
            FileName = fileName,
            Filter = $"{L.T("Файл драйвера", "Driver file", "驱动程序文件")} (*{saveExtension})|*{saveExtension}",
            AddExtension = true,
            DefaultExt = saveExtension.TrimStart('.'),
            OverwritePrompt = true
        };
        var result = ThemePalette.ResolveSafeOwner(owner) is { } safeOwner
            ? dialog.ShowDialog(safeOwner)
            : dialog.ShowDialog();
        return result == DialogResult.OK ? dialog.FileName : null;
    }

    internal async Task<string> DownloadAsync(
        DriverUpdate update,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var chosenPath = PromptSavePath(update)
            ?? throw new OperationCanceledException(cancellationToken);
        return await DownloadToPathAsync(update, chosenPath, progress, cancellationToken);
    }

    internal async Task<string> DownloadToPathAsync(
        DriverUpdate update,
        string chosenFilePath,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var (fileToSave, _, tempDir) = await DownloadAndVerifyFileAsync(update, progress, cancellationToken);
        try
        {
            var destinationPath = Path.ChangeExtension(chosenFilePath, Path.GetExtension(fileToSave));
            if (!destinationPath.Equals(chosenFilePath, StringComparison.OrdinalIgnoreCase)
                && File.Exists(destinationPath)
                && MessageBox.Show(
                    L.T($"Файл {Path.GetFileName(destinationPath)} уже существует. Заменить его?",
                        $"The file {Path.GetFileName(destinationPath)} already exists. Replace it?",
                        $"文件 {Path.GetFileName(destinationPath)} 已存在。是否替换？"),
                    L.T("Сохранить драйвер", "Save driver", "保存驱动程序"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
                throw new OperationCanceledException(cancellationToken);
            File.Copy(fileToSave, destinationPath, overwrite: true);
            AppLog.Info($"Saved verified driver package to {destinationPath}");
            return destinationPath;
        }
        finally
        {
            DriverTransferService.TryDeleteDirectoryBestEffort(tempDir);
        }
    }

    internal async Task<string> DownloadToFolderAsync(
        DriverUpdate update,
        string destinationFolder,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var (fileToSave, originalPackageName, tempDir) = await DownloadAndVerifyFileAsync(update, progress, cancellationToken);
        try
        {
            Directory.CreateDirectory(destinationFolder);
            var ext = Path.GetExtension(fileToSave);
            var baseName = Path.GetFileNameWithoutExtension(originalPackageName);
            var fileName = SafeFileName($"{update.Component.Name}_{update.Version}_{baseName}") + ext;
            var destinationPath = Path.Combine(destinationFolder, fileName);
            File.Copy(fileToSave, destinationPath, overwrite: true);
            AppLog.Info($"Saved verified driver package to {destinationPath}");
            return destinationPath;
        }
        finally
        {
            DriverTransferService.TryDeleteDirectoryBestEffort(tempDir);
        }
    }

    private async Task<(string VerifiedFilePath, string OriginalPackageName, string TempPackageDirectory)> DownloadAndVerifyFileAsync(
        DriverUpdate update,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        var safeVersion = SafeFileName(update.Version);
        var packageDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MagicTray", "DriverUpdates", $"{update.Component.Id}_{safeVersion}_{Guid.NewGuid():N}");

        var downloadUrl = GetDownloadUrl(update.DownloadBaseUrl);
        var originalPackageName = GetOriginalPackageName(downloadUrl)
            ?? SafeFileName(update.PackageTitle ?? update.Component.DisplayName);
        var extension = Path.GetExtension(downloadUrl.AbsolutePath);
        if (string.IsNullOrWhiteSpace(extension) || extension.Length > 8)
            extension = ".download";

        Directory.CreateDirectory(packageDirectory);
        try
        {
            var packagePath = Path.Combine(packageDirectory, "package" + extension);
            var extractDirectory = Path.Combine(packageDirectory, "package");
            if (Directory.Exists(extractDirectory))
                Directory.Delete(extractDirectory, recursive: true);

            AppLog.Info($"Downloading driver {update.Component.Name} {update.Version} from {downloadUrl.Host}");
            await DownloadFileWithRetryAsync(downloadUrl, packagePath, progress, cancellationToken);

            if (!string.IsNullOrWhiteSpace(update.Sha256))
            {
                await using var package = File.OpenRead(packagePath);
                var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(package, cancellationToken));
                if (!actualHash.Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(L.T(
                        "Контрольная сумма пакета драйвера не совпадает.",
                        "The driver package checksum does not match.",
                        "驱动程序包校验和不匹配。"));
            }

            var fileToSave = packagePath;
            if (IsZipPackage(packagePath))
            {
                Directory.CreateDirectory(extractDirectory);
                ExtractSafely(packagePath, extractDirectory);
                ExtractNestedArchivesSafely(extractDirectory);
                var installer = Directory.GetFiles(extractDirectory, "*.exe", SearchOption.AllDirectories)
                    .OrderByDescending(path => new FileInfo(path).Length)
                    .FirstOrDefault();
                if (installer is not null)
                    fileToSave = installer;
            }
            var fromOfficialSupport = IsOfficialDownloadHost(downloadUrl.Host);
            if (Path.GetExtension(fileToSave).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                VerifyInstallerSignature(fileToSave, requireHonorPublisher: !fromOfficialSupport);
            else if (!fromOfficialSupport && string.IsNullOrWhiteSpace(update.Sha256))
                throw new InvalidDataException(L.T(
                    "Не удалось проверить целостность пакета драйвера.",
                    "The driver package integrity could not be verified.",
                    "无法验证驱动程序包的完整性。"));

            return (fileToSave, originalPackageName, packageDirectory);
        }
        catch
        {
            DriverTransferService.TryDeleteDirectoryBestEffort(packageDirectory);
            throw;
        }
    }

    internal static async Task DownloadFileWithRetryAsync(
        Uri downloadUrl,
        string packagePath,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
    {
        try
        {
            await DownloadFileWithRetryAsync(Http, downloadUrl, packagePath, progress, cancellationToken);
        }
        catch (Exception ex) when (ApplicationUpdateService.HasSystemProxyFor(downloadUrl)
            && ApplicationUpdateService.IsProxyFallbackTrigger(ex, cancellationToken))
        {
            AppLog.Info($"Driver download via system proxy failed for {downloadUrl.Host} ({ex.Message}); retrying direct without proxy.");
            await DownloadFileWithRetryAsync(DirectHttp, downloadUrl, packagePath, progress, cancellationToken);
        }
    }

    internal static async Task DownloadFileWithRetryAsync(
        HttpClient client,
        Uri downloadUrl,
        string packagePath,
        IProgress<int>? progress,
        CancellationToken cancellationToken,
        TimeSpan? headerTimeoutOverride = null,
        TimeSpan? readStallTimeoutOverride = null)
    {
        const int maxAttempts = 2;
        var headerTimeout = headerTimeoutOverride ?? TimeSpan.FromSeconds(25);
        var stallTimeout = readStallTimeoutOverride ?? TimeSpan.FromSeconds(30);

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, downloadUrl);
                request.Headers.ConnectionClose = true;

                using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                headerCts.CancelAfter(headerTimeout);

                using var response = await client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, headerCts.Token);
                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                    throw new HttpRequestException(L.T(
                        "Файл драйвера больше недоступен на сервере HONOR. Обновите список драйверов.",
                        "The driver file is no longer available on the HONOR server. Refresh the driver list.",
                        "该驱动程序文件已无法从 HONOR 服务器获取。请刷新驱动程序列表。"),
                        null, response.StatusCode);
                response.EnsureSuccessStatusCode();

                var total = response.Content.Headers.ContentLength;
                if (total is null or <= 0)
                    progress?.Report(-1);

                await using var source = await response.Content.ReadAsStreamAsync(headerCts.Token);
                await using var destination = new FileStream(
                    packagePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
                var buffer = new byte[81920];
                long written = 0;
                int lastReportedPercent = -1;

                while (true)
                {
                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    readCts.CancelAfter(stallTimeout);
                    int read = await source.ReadAsync(buffer, readCts.Token);
                    if (read <= 0)
                        break;

                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    written += read;
                    if (total > 0)
                    {
                        int percent = (int)Math.Clamp(written * 100 / total.Value, 0, 100);
                        if (percent != lastReportedPercent)
                        {
                            lastReportedPercent = percent;
                            progress?.Report(percent);
                        }
                    }
                }
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or HttpRequestException or IOException)
            {
                if (ex is HttpRequestException httpEx && httpEx.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
                    throw;

                try
                {
                    if (File.Exists(packagePath))
                        File.Delete(packagePath);
                }
                catch { }

                if (attempt < maxAttempts)
                {
                    AppLog.Info($"Driver download attempt {attempt}/{maxAttempts} timed out or failed for {downloadUrl.Host} ({ex.Message}); retrying on fresh connection");
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                    continue;
                }

                if (ex is OperationCanceledException or TimeoutException)
                    throw new TimeoutException(L.T(
                        "Сервер HONOR не отвечает на загрузку файла. Попробуйте повторить чуть позже.",
                        "HONOR server timed out while downloading the file. Please try again shortly.",
                        "HONOR 服务器下载超时，请稍后重试。"), ex);
                throw;
            }
        }
    }

    private static bool IsZipPackage(string path)
    {
        Span<byte> signature = stackalloc byte[4];
        using var stream = File.OpenRead(path);
        return stream.Read(signature) == signature.Length
            && signature[0] == (byte)'P' && signature[1] == (byte)'K';
    }

    private static readonly SearchValues<char> InvalidFileNameChars =
        SearchValues.Create(Path.GetInvalidFileNameChars());

    private static string SafeFileName(string value)
    {
        var name = string.Create(value.Length, value, (span, source) =>
        {
            for (var index = 0; index < source.Length; index++)
                span[index] = InvalidFileNameChars.Contains(source[index]) ? '_' : source[index];
        }).Trim();
        return string.IsNullOrWhiteSpace(name) ? "HONOR-driver" : name;
    }

    private static string? GetOriginalPackageName(Uri downloadUrl)
    {
        var pathName = Uri.UnescapeDataString(Path.GetFileName(downloadUrl.AbsolutePath));
        var encoded = Path.GetFileNameWithoutExtension(pathName);
        if (encoded.Length is > 0 and <= 8192)
        {
            try
            {
                var base64 = encoded.Replace('-', '+').Replace('_', '/');
                base64 += new string('=', (4 - base64.Length % 4) % 4);
                using var compressed = new MemoryStream(Convert.FromBase64String(base64));
                using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
                using var document = JsonDocument.Parse(gzip);
                var fileName = Text(document.RootElement, "fileName");
                if (!string.IsNullOrWhiteSpace(fileName))
                    return SafeFileName(Path.GetFileName(fileName));
            }
            catch (Exception exception) when (exception is FormatException
                or InvalidDataException or JsonException)
            {
                // Some support links use a regular file path instead of an encoded descriptor.
            }
        }

        return string.IsNullOrWhiteSpace(Path.GetExtension(pathName)) ? null : SafeFileName(pathName);
    }

    private static List<DriverComponent> ReadInstalledComponents()
    {
        // Win32_PnPSignedDriver - самый медленный запрос всей проверки.
        // Однопроходное перечисление отдаёт объекты по мере готовности
        // и не держит весь результат в памяти.
        using var searcher = new ManagementObjectSearcher(
            "SELECT DeviceName, DeviceID, DeviceClass, DriverVersion, DriverProviderName "
            + "FROM Win32_PnPSignedDriver")
        {
            Options = ForwardOnly()
        };
        using var results = searcher.Get();
        var driverList = new List<PnpDriver>();
        foreach (var item in results)
        {
            using var driver = item;
            var version = Convert.ToString(driver["DriverVersion"]) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(version))
                continue;
            driverList.Add(new PnpDriver(
                Convert.ToString(driver["DeviceName"]) ?? string.Empty,
                Convert.ToString(driver["DeviceID"]) ?? string.Empty,
                version,
                Convert.ToString(driver["DriverProviderName"]) ?? string.Empty,
                Convert.ToString(driver["DeviceClass"]) ?? string.Empty));
        }
        var drivers = driverList.ToArray();
        var components = MatchPnpDrivers(drivers, HardwareCapabilities.Current.CpuVendor);
        if (!components.Any(c => c.Id == 76) && TryReadInstalledCameraExtensionComponent() is { } camExtComp)
            components.Add(camExtComp);
        if (TryReadInstalledOsdComponent() is { } osdComp)
            components.Add(osdComp);

        using var biosSearcher = new ManagementObjectSearcher("SELECT SMBIOSBIOSVersion FROM Win32_BIOS");
        using var biosResults = biosSearcher.Get();
        string? biosVersion = null;
        foreach (ManagementBaseObject item in biosResults)
        {
            using (item)
            {
                if (biosVersion is not null)
                    continue;
                var candidate = Convert.ToString(item["SMBIOSBIOSVersion"]);
                if (!string.IsNullOrWhiteSpace(candidate))
                    biosVersion = candidate;
            }
        }
        var biosPackageType = ReadWmiComputerSystemModel();
        if (string.IsNullOrWhiteSpace(biosPackageType))
        {
            biosPackageType = Convert.ToString(
                Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", string.Empty));
        }
        if (!string.IsNullOrWhiteSpace(biosVersion))
            components.Add(new DriverComponent(23, "BIOS", "BIOS", biosVersion, biosPackageType ?? string.Empty));

        using var missingSearcher = new ManagementObjectSearcher(
            "SELECT Name, DeviceID, PNPClass FROM Win32_PnPEntity WHERE ConfigManagerErrorCode = 28")
        {
            Options = ForwardOnly()
        };
        using var missingResults = missingSearcher.Get();
        // Однонаправленная выборка освобождает строку при переходе к следующей,
        // поэтому значения копируются во время обхода, а сортируются копии:
        // OrderBy по живой выборке читал уже освобождённые объекты.
        var missingDevices = new List<(string? Name, string? DeviceId, string? PnpClass)>();
        foreach (var item in missingResults)
        {
            using var device = item;
            missingDevices.Add((
                Convert.ToString(device["Name"]),
                Convert.ToString(device["DeviceID"]),
                Convert.ToString(device["PNPClass"])));
        }

        var missingDeviceId = -1;
        foreach (var (name, deviceId, pnpClass) in missingDevices
                     .OrderBy(device => device.DeviceId, StringComparer.OrdinalIgnoreCase))
        {
            components.Add(new DriverComponent(
                missingDeviceId--,
                "MissingDevice",
                string.IsNullOrWhiteSpace(name)
                    ? L.T("Неизвестное устройство", "Unknown device", "未知设备")
                    : name,
                "0",
                pnpClass ?? string.Empty,
                deviceId));
        }

        return components.GroupBy(component => component.Id).Select(group => group.First()).ToList();
    }

    private static readonly HashSet<int> IntelOnlyComponentIds = [2, 4, 6, 55, 56, 65, 73, 79, 80];
    private static readonly HashSet<int> AmdOnlyComponentIds = [310, 311, 312, 313, 314, 315, 316, 317, 318];

    internal static List<DriverComponent> MatchPnpDrivers(PnpDriver[] drivers, CpuVendor cpuVendor)
    {
        var components = new List<DriverComponent>();
        Add(components, drivers, 87, "VDisplay", "Virtual Display", d => Has(d, "virtual display"));
        Add(components, drivers, 88, "VHID", "Virtual HID", d => Has(d, "virtual hid"));
        Add(components, drivers, 12, "WDT", "Watchdog", d => Has(d, "wdtdevice") || IdHas(d, "WDT0001"));
        Add(components, drivers, 1, "Chipset", "Chipset",
        [
            d => Has(d, "lpc") || Has(d, "espi") || Has(d, "smbus") || Has(d, "sm bus")
                || Has(d, "chipset") || IdHas(d, "VEN_1022&DEV_790B"),
            d => Has(d, "amd pci") && !IsGenericProvider(d)
        ]);
        Add(components, drivers, 2, "ME", "Intel Management Engine", d => Has(d, "management engine interface"));
        // Display adapters are matched by hardware vendor and device class instead
        // of by name: Windows localises adapter names and they differ between Arc,
        // Iris, UHD and Radeon parts.  The integrated GPU is preferred because that
        // is the one HONOR ships a package for.
        Add(components, drivers, 3, "Graphics", "Graphics",
        [
            d => IsDisplayAdapter(d, "VEN_8086"),
            d => IsDisplayAdapter(d, "VEN_1002"),
            d => IsDisplayAdapter(d, "VEN_10DE")
        ]);
        bool mainGraphicsIsNvidia = components.Any(c =>
            c.Id == 3 && !string.IsNullOrWhiteSpace(c.DeviceName)
            && c.DeviceName.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase));
        if (components.Any(c => c.Id == 3) && !mainGraphicsIsNvidia && drivers.Any(d => IsDisplayAdapter(d, "VEN_10DE")))
        {
            Add(components, drivers, 301, "NvGraphics", "NVIDIA Graphics", d => IsDisplayAdapter(d, "VEN_10DE"));
        }
        if (!mainGraphicsIsNvidia && !components.Any(c => c.Id == 301) && TryReadNvidiaDisplayDriverFromRegistry() is { } nvReg)
        {
            components.Add(nvReg);
        }
        Add(components, drivers, 4, "SerialIO", "Serial IO", d => Has(d, "serial io"));
        Add(components, drivers, 6, "DPTF", "Platform framework", d =>
            Has(d, "innovation platform framework manager")
            || Has(d, "dynamic platform and thermal framework"));
        Add(components, drivers, 14, "Audio", "Audio",
        [
            d => IdHas(d, "FUNC_01") && Has(d, "audio")
                && !Has(d, "display audio")
                && !IdHas(d, "VEN_8086") && !IdHas(d, "VEN_10DE") && !IdHas(d, "VEN_1002"),
            d => IdHas(d, "FUNC_01") && Has(d, "audio"),
            d => ClassIs(d, "MEDIA")
                && (IdHas(d, "VEN_10EC") || IdHas(d, "VEN_14F1") || Has(d, "realtek") || Has(d, "senary"))
                && !Has(d, "display audio")
                && !IdHas(d, "VEN_8086") && !IdHas(d, "VEN_10DE") && !IdHas(d, "VEN_1002")
        ]);
        Add(components, drivers, 15, "WiFi", "Wi-Fi", d =>
            ClassIs(d, "NET")
            && (d.DeviceId.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)
                || d.DeviceId.StartsWith("USB\\", StringComparison.OrdinalIgnoreCase))
            && (Has(d, "wi-fi") || Has(d, "wifi") || Has(d, "wireless") || Has(d, "wlan")
                || Has(d, "802.11") || Has(d, "fastconnect") || Has(d, "qcnfa") || Has(d, "wcn"))
            && !Has(d, "virtual")
            && !IsGenericProvider(d));
        Add(components, drivers, 16, "BT", "Bluetooth", d =>
            (ClassIs(d, "BLUETOOTH") || Has(d, "bluetooth")) && !IsGenericProvider(d));
        Add(components, drivers, 18, "EgisFingerPrint", "Fingerprint", d =>
            ClassIs(d, "BIOMETRIC") || Has(d, "fingerprint"), FingerprintPackageType);
        Add(components, drivers, 41, "Monitor", "Monitor", d =>
            (ClassIs(d, "MONITOR")
                || d.DeviceId.StartsWith("DISPLAY\\", StringComparison.OrdinalIgnoreCase)
                || d.DeviceId.StartsWith("MONITOR\\", StringComparison.OrdinalIgnoreCase))
            && !IsGenericProvider(d));
        Add(components, drivers, 52, "NFC", "NFC", d => Has(d, "nfc") || IdHas(d, "NTAG"));
        Add(components, drivers, 55, "PPM", "Intel PPM", d => !Has(d, "amd") && Has(d, "ppm provisioning"));
        Add(components, drivers, 56, "TXT", "Intel TXT", d => Has(d, "txt authenticated"));
        // Windows localises most Smart Sound endpoint names, so match the part of
        // the product name that stays in English and let the shared package version
        // of the matched devices win.
        Add(components, drivers, 65, "ISST", "Intel Smart Sound", d => Has(d, "smart sound"));
        Add(components, drivers, 73, "iPMT", "Intel PMT", d => Has(d, "platform monitoring technology"));
        // The Gaussian & Neural Accelerator of pre-Meteor Lake platforms shares the
        // ComputeAccelerator class with the NPU but is versioned separately, so
        // reporting it as the NPU would invent an update on every such machine.
        var npuDisplayName = cpuVendor == CpuVendor.Amd ? "NPU" : "Intel NPU";
        Add(components, drivers, 74, "NPU", npuDisplayName, d =>
            !Has(d, "gaussian") && !Has(d, "gna")
            && (ClassIs(d, "COMPUTEACCELERATOR") || ClassIs(d, "NEURALPROCESSOR")
                || Has(d, "npu") || Has(d, "neural processor") || Has(d, "ai boost")
                || Has(d, "amd ipu") || (Has(d, "ipu") && IdHas(d, "VEN_1022"))
                || Has(d, "amd mep") || (IdHas(d, "VEN_1022") && (IdHas(d, "DEV_1502") || IdHas(d, "DEV_17F0")))));
        Add(components, drivers, 76, "LuxvisionsCameraDrv", "Camera", d =>
            (ClassIs(d, "CAMERA") || ClassIs(d, "IMAGE") || Has(d, "camera")) && !IsGenericProvider(d),
            appName: "HonorCamera");
        Add(components, drivers, 78, "MEP", "Windows Studio Effects", d =>
            (IdHas(d, "MEP_") || IdHas(d, "MEP&") || IdHas(d, "MEP_CAM") || IdHas(d, "MEP_VEN"))
            && (Has(d, "windows camera effects") || Has(d, "windows studio effects")),
            preferHighestVersion: true);
        Add(components, drivers, 79, "ISH", "Intel ISH", d =>
            Has(d, "integrated sensor solution") || Has(d, "integrated sensor hub"));
        Add(components, drivers, 80, "GNA", "Intel GNA", d =>
            Has(d, "gna scoring accelerator")
            || Has(d, "gaussian & neural accelerator")
            || Has(d, "gaussian and neural accelerator"));

        // AMD platform drivers (HONOR MagicBook X Plus / Pro AMD)
        Add(components, drivers, 310, "AMDPSP", "AMD PSP", d =>
            Has(d, "amd psp")
            || (IdHas(d, "VEN_1022") && (Has(d, "psp") || IdHas(d, "DEV_15C7") || IdHas(d, "DEV_1649")
                || IdHas(d, "DEV_15DF") || IdHas(d, "DEV_14CA") || IdHas(d, "DEV_17E0"))));
        Add(components, drivers, 311, "AMDPMF", "AMD PMF", d =>
            Has(d, "amd pmf") || Has(d, "platform management framework")
            || IdHas(d, "AMDI0100") || IdHas(d, "AMDI0102") || IdHas(d, "AMDI0103"));
        Add(components, drivers, 312, "AMDPPM", "AMD PPM", d =>
            ((Has(d, "amd") && (Has(d, "ppm") || Has(d, "provisioning"))) || IdHas(d, "AMDI0050"))
            && !IsGenericProvider(d));
        Add(components, drivers, 313, "AMDI2C", "AMD I2C", d =>
            (Has(d, "amd") && Has(d, "i2c")) || IdHas(d, "AMDI0010"));
        Add(components, drivers, 314, "AMDPEP", "AMD MicroPEP", d =>
            Has(d, "micropep") || Has(d, "micro-pep")
            || (Has(d, "amd") && Has(d, "pep")) || IdHas(d, "AMDI0005") || IdHas(d, "AMDI0007"));
        Add(components, drivers, 315, "AMDGPIO", "AMD GPIO", d =>
            (Has(d, "amd") && Has(d, "gpio")) || IdHas(d, "AMDI0030") || IdHas(d, "AMDI0031"));
        Add(components, drivers, 316, "AMDSFH", "AMD Sensor Fusion Hub", d =>
            Has(d, "sensor fusion hub") || Has(d, "amdsfh"));
        Add(components, drivers, 317, "AMDACP", "AMD Audio CoProcessor", d =>
            Has(d, "audio coprocessor") || (Has(d, "amd") && Has(d, "acp")) || IdHas(d, "DEV_15E2"));
        Add(components, drivers, 318, "AMDUSB", "AMD USB4 / Retimer", d =>
            (Has(d, "retimer") || Has(d, "retime") || (Has(d, "amd") && Has(d, "usb4")))
            && !IsGenericProvider(d));

        return components;
    }

    /// <summary>
    /// HONOR OSD больше не обязателен (MagicTray сам обрабатывает F7/F8, настраиваемые Fn+F10–F12
    /// и прозрачные уведомления в углу), поэтому строгий красный баннер не показывается.
    /// </summary>
    internal static bool ShouldWarnMissingOsd(bool isHonorDevice, bool osdInstalled, bool officialManagerInstalled)
        => false;

    internal static bool IsOsdInstalled()
    {
        try
        {
            if (TryReadInstalledOsdComponent() is not null)
                return true;

            using var svc = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\OSDServer");
            return svc is not null;
        }
        catch
        {
            return false;
        }
    }

    internal static string GetMissingOsdShortWarning() => L.T(
        "HONOR OSD не установлен — MagicTray сам обрабатывает F7 (микрофон), F8 (камера), настраиваемые Fn+F10–F12 и показывает прозрачные уведомления в углу.",
        "HONOR OSD is not installed — MagicTray natively handles F7 (mic), F8 (camera), customizable Fn+F10–F12, and translucent corner notifications.",
        "未安装 HONOR OSD — MagicTray 自动接管 F7（麦克风）、F8（摄像头）、自定义 Fn+F10–F12 并显示半透明角落提示。");

    internal static string GetMissingOsdDetailedWarning() => GetMissingOsdShortWarning() + "\r\n" + L.T(
        "При желании компонент «Горячие клавиши и индикаторы (OSD)» можно дополнительно установить из списка ниже (для фирменных крупных иконок по центру экрана и Fn+R).",
        "Optionally, you can install \"Hotkeys & On-Screen Display (OSD)\" from the list below if you want the official center-screen icons and Fn+R.",
        "如需官方居中大图标与 Fn+R，也可按需从下方列表安装“快捷键与屏幕提示 (OSD)”。");

    private static DriverComponent? TryReadNvidiaDisplayDriverFromRegistry()
    {
        try
        {
            using var displayClass = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (displayClass is null)
                return null;

            foreach (var subName in displayClass.GetSubKeyNames())
            {
                if (!int.TryParse(subName, out _))
                    continue;
                using var sub = displayClass.OpenSubKey(subName);
                if (sub is null)
                    continue;

                var desc = Convert.ToString(sub.GetValue("DriverDesc"))?.Trim() ?? string.Empty;
                var matchingId = Convert.ToString(sub.GetValue("MatchingDeviceId"))?.Trim() ?? string.Empty;
                if (!desc.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                    && !matchingId.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase))
                    continue;

                var ver = Convert.ToString(sub.GetValue("DriverVersion"))?.Trim();
                if (string.IsNullOrWhiteSpace(ver))
                    continue;

                var provider = Convert.ToString(sub.GetValue("ProviderName"))?.Trim();
                return new DriverComponent(301, "NvGraphics", "NVIDIA Graphics", ver, "DISPLAY",
                    string.IsNullOrWhiteSpace(desc) ? "NVIDIA Graphics" : desc,
                    Provider: provider, DeviceId: matchingId);
            }
        }
        catch
        {
        }
        return null;
    }

    private static DriverComponent? TryReadInstalledCameraExtensionComponent()
    {
        try
        {
            string? dllPath = CameraMuteController.ResolveMultipinMftDllPath();
            string? version = CameraMuteController.TryReadMultipinMftFileVersion();

            if (string.IsNullOrWhiteSpace(version))
            {
                using var packages = Registry.LocalMachine.OpenSubKey(@"SYSTEM\DriverDatabase\DriverPackages");
                if (packages is not null)
                {
                    foreach (string subName in packages.GetSubKeyNames())
                    {
                        if (!subName.Contains("honorcamera", StringComparison.OrdinalIgnoreCase)
                            && !subName.Contains("luxvisions", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        using var pkgKey = packages.OpenSubKey(subName);
                        if (pkgKey?.GetValue("Version") is byte[] verBytes && verBytes.Length >= 40)
                        {
                            ushort rev = BitConverter.ToUInt16(verBytes, 32);
                            ushort build = BitConverter.ToUInt16(verBytes, 34);
                            ushort minor = BitConverter.ToUInt16(verBytes, 36);
                            ushort major = BitConverter.ToUInt16(verBytes, 38);
                            if (major > 0 || minor > 0 || build > 0 || rev > 0)
                            {
                                version = $"{major}.{minor}.{build}.{rev}";
                                break;
                            }
                        }
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(version))
                return null;

            string deviceLabel = !string.IsNullOrWhiteSpace(dllPath)
                ? Path.GetFileName(dllPath)
                : "honorcamera.dll";
            return new DriverComponent(76, "LuxvisionsCameraDrv", "Camera", version, string.Empty, deviceLabel, "HonorCamera", "Honor");
        }
        catch
        {
            return null;
        }
    }

    private static DriverComponent? TryReadInstalledOsdComponent()
    {
        try
        {
            bool hasOsdService = false;
            try
            {
                using var svc = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\OSDServer");
                hasOsdService = svc is not null;
            }
            catch { }

            string[] roots =
            [
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            ];
            foreach (var rootPath in roots)
            {
                using var root = Registry.LocalMachine.OpenSubKey(rootPath);
                if (root is null)
                    continue;
                foreach (var subName in root.GetSubKeyNames())
                {
                    using var sub = root.OpenSubKey(subName);
                    var displayName = Convert.ToString(sub?.GetValue("DisplayName"))?.Trim();
                    if (string.IsNullOrWhiteSpace(displayName))
                        continue;

                    var publisher = Convert.ToString(sub?.GetValue("Publisher"))?.Trim() ?? string.Empty;
                    bool isHonorOsd = displayName.Equals("OSD", StringComparison.OrdinalIgnoreCase)
                        && (publisher.Contains("Honor", StringComparison.OrdinalIgnoreCase)
                            || publisher.Contains("Huawei", StringComparison.OrdinalIgnoreCase)
                            || hasOsdService);
                    bool isNamedHonorOsd = displayName.StartsWith("HONOR OSD", StringComparison.OrdinalIgnoreCase)
                        || displayName.StartsWith("Huawei OSD", StringComparison.OrdinalIgnoreCase);
                    if (!isHonorOsd && !isNamedHonorOsd)
                        continue;

                    var ver = Convert.ToString(sub?.GetValue("DisplayVersion"))?.Trim();
                    if (!string.IsNullOrWhiteSpace(ver))
                        return new DriverComponent(38, "OSD", "HONOR OSD", ver, "APP", "HONOR OSD", Provider: publisher);
                }
            }
        }
        catch
        {
        }
        return null;
    }

    internal static bool IsPcManagerPackage(string? title, string? categoryName)
    {
        static bool Matches(string? text) => !string.IsNullOrWhiteSpace(text)
            && (text.Contains("PC Manager", StringComparison.OrdinalIgnoreCase)
                || text.Contains("PCManager", StringComparison.OrdinalIgnoreCase)
                || text.Contains("HonorPCManager", StringComparison.OrdinalIgnoreCase)
                || text.Contains("HonorDeviceManager", StringComparison.OrdinalIgnoreCase)
                || text.Contains("电脑管家", StringComparison.Ordinal)
                || text.Contains("Диспетчер ПК", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Компьютерный менеджер", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Менеджер ПК", StringComparison.OrdinalIgnoreCase));

        return Matches(title) || Matches(categoryName);
    }

    internal static List<DriverComponent> AddMissingCatalogComponents(
        IReadOnlyCollection<DriverComponent> installed,
        CpuVendor cpuVendor = CpuVendor.Unknown)
    {
        var result = installed.ToList();
        var installedIds = installed.Select(component => component.Id).ToHashSet();
        foreach (var item in ComponentCatalog)
        {
            if (cpuVendor == CpuVendor.Amd && IntelOnlyComponentIds.Contains(item.Id))
                continue;
            if (cpuVendor == CpuVendor.Intel && AmdOnlyComponentIds.Contains(item.Id))
                continue;

            if (!installedIds.Contains(item.Id))
            {
                var displayName = item.Id == 74 && cpuVendor == CpuVendor.Amd ? "NPU" : item.DisplayName;
                result.Add(new DriverComponent(
                    item.Id, item.Name, displayName, "0", string.Empty, AppName: item.AppName));
            }
        }
        return result;
    }

    internal static List<DriverComponent> FilterVisibleComponents(
        IEnumerable<DriverComponent> requestComponents,
        IEnumerable<DriverComponent> siteComponents,
        IEnumerable<DriverUpdate> updates,
        IReadOnlyDictionary<int, string> availableVersions)
    {
        var updateIds = updates.Select(u => u.Component.Id).ToHashSet();
        return requestComponents.Concat(siteComponents)
            .Where(c => !IsPcManagerPackage(c.DeviceName ?? c.Name, c.DisplayName))
            .Where(c => c.Id < 0
                || !string.Equals(c.CurrentVersion, "0", StringComparison.Ordinal)
                || updateIds.Contains(c.Id)
                || availableVersions.ContainsKey(c.Id))
            .GroupBy(component => component.Id)
            .Select(group => group.First())
            .ToList();
    }

    private static void Add(
        ICollection<DriverComponent> components,
        IEnumerable<PnpDriver> drivers,
        int id,
        string name,
        string displayName,
        Func<PnpDriver, bool> predicate,
        Func<PnpDriver, string>? packageType = null,
        string? appName = null,
        bool preferHighestVersion = false)
        => Add(components, drivers, id, name, displayName, [predicate], packageType, appName, preferHighestVersion);

    // Records the installed version of one HONOR component.  The predicates are
    // tried in order and the first one matching any device wins, so a precise rule
    // can be stated ahead of a broader fallback.
    private static void Add(
        ICollection<DriverComponent> components,
        IEnumerable<PnpDriver> drivers,
        int id,
        string name,
        string displayName,
        Func<PnpDriver, bool>[] predicates,
        Func<PnpDriver, string>? packageType = null,
        string? appName = null,
        bool preferHighestVersion = false)
    {
        foreach (var predicate in predicates)
        {
            var match = SelectRepresentative(drivers.Where(predicate).ToArray(), preferHighestVersion);
            if (match is null)
                continue;
            components.Add(new DriverComponent(id, name, displayName, match.Version,
                packageType?.Invoke(match) ?? string.Empty, match.DeviceName, appName,
                match.Provider, match.DeviceId));
            return;
        }
    }

    // Picks the device whose driver version stands for the installed package.  A
    // HONOR package installs the same version on every device it covers, so the
    // version shared by most of the matched devices is the reliable answer; taking
    // the highest one instead used to pick an unrelated device that merely shared a
    // keyword, which made the component look out of date.
    // For Windows Studio Effects (MEP), inbox stub subcomponents share 1.0.41.0 and
    // can outnumber a newer 3.0.6.0 MEP update, so preferHighestVersion overrides count.
    private static PnpDriver? SelectRepresentative(IReadOnlyCollection<PnpDriver> matches, bool preferHighestVersion = false)
    {
        if (matches.Count == 0)
            return null;
        var vendorMatches = matches.Where(driver => !IsGenericProvider(driver)).ToArray();
        var candidates = vendorMatches.Length > 0 ? vendorMatches : matches;
        var grouped = candidates.GroupBy(driver => driver.Version, StringComparer.OrdinalIgnoreCase);
        var bestGroup = preferHighestVersion
            ? grouped
                .OrderByDescending(group => VersionParts(group.Key), VersionPartComparer.Instance)
                .ThenByDescending(group => group.Count())
                .First()
            : grouped
                .OrderByDescending(group => group.Count())
                .ThenByDescending(group => VersionParts(group.Key), VersionPartComparer.Instance)
                .First();
        return bestGroup
            .OrderBy(driver => driver.DeviceName, StringComparer.OrdinalIgnoreCase)
            .First();
    }

    private static (
        IReadOnlyList<DriverUpdate> Updates,
        IReadOnlyDictionary<int, string> AvailableVersions) ParseUpdates(
        JsonElement root,
        IReadOnlyList<DriverComponent> components)
    {
        var result = new List<DriverUpdate>();
        var availableVersions = new Dictionary<int, string>();
        if (!root.TryGetProperty("status", out var status) || status.GetString() != "0"
            || !root.TryGetProperty("components", out var serverComponents))
            return (result, availableVersions);

        var byId = components.ToDictionary(component => component.Id);
        foreach (var item in serverComponents.EnumerateArray())
        {
            if (!TryInt(item, "componentID", out var id) || !byId.TryGetValue(id, out var component))
                continue;
            if (IsPcManagerPackage(Text(item, "name"), component.DisplayName))
                continue;
            var version = Text(item, "version") ?? Text(item, "name") ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(version)
                && (!availableVersions.TryGetValue(id, out var availableVersion)
                    || CompareVersions(version, availableVersion) > 0))
                availableVersions[id] = version;
            var url = Text(item, "url") ?? string.Empty;
            if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(url))
                continue;
            _ = long.TryParse(Text(item, "size"), out var size);
            result.Add(new DriverUpdate(component, version, Text(item, "versionID") ?? string.Empty,
                url, size, Text(item, "sha256") ?? Text(item, "hash"),
                NormalizeReleaseDate(Text(item, "releaseDate") ?? Text(item, "updateTime") ?? Text(item, "date")),
                IsNewerVersion(version, component.CurrentVersion)));
        }
        return (result, availableVersions);
    }

    private static async Task<(
        IReadOnlyList<DriverComponent> Components,
        IReadOnlyList<DriverUpdate> Updates,
        IReadOnlyDictionary<int, string> AvailableVersions,
        bool IsComplete,
        bool CatalogMatched,
        string? MatchedCatalogDescription,
        string? FailureDetails)> CheckSupportSiteAsync(
        MachineIdentity machine,
        IReadOnlyList<DriverComponent> components,
        CancellationToken cancellationToken)
    {
        var hadFailure = false;
        string? lastFailureDetail = null;
        var knownOfferings = KnownSupportOfferings(machine);
        // Если для известного offering региональный маршрут отказал, переходим к запасному региону.
        foreach (var endpoint in SupportEndpoints)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var (offerings, matchedDescription) = knownOfferings.Count > 0
                    ? (knownOfferings, KnownSupportDescription(machine))
                    : await ResolveSupportOfferingsAsync(endpoint, machine, timeout.Token);
                if (offerings.Count == 0)
                    continue;

                var result = await ReadSupportPackagesAsync(
                    endpoint, offerings, components, timeout.Token);
                if (result.Updates.Count > 0)
                {
                    AppLog.Info($"Official HONOR support matched {string.Join(',', offerings)} "
                        + $"({matchedDescription ?? machine.DeviceName}, via {endpoint.CountryCode}); {result.Updates.Count} package(s)");
                    return (result.Components, result.Updates, result.AvailableVersions, true, true, matchedDescription, null);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                lastFailureDetail = $"{endpoint.CountryCode} ({new Uri(endpoint.ApiUrl).Host}): Timeout";
                AppLog.Error($"HONOR support catalog {lastFailureDetail}");
                hadFailure = true;
            }
            catch (Exception exception)
            {
                lastFailureDetail = $"{endpoint.CountryCode} ({new Uri(endpoint.ApiUrl).Host}): {FormatNetworkFailureReason(exception)}";
                AppLog.Error($"HONOR support catalog {lastFailureDetail}", exception);
                hadFailure = true;
            }
        }
        AppLog.Info($"Official HONOR support has no catalog match for {machine.DeviceName}/{machine.CVersion}");
        return ([], [], new Dictionary<int, string>(), !hadFailure, false, null, hadFailure ? lastFailureDetail : null);
    }

    // A verified model to offering shortcut for the machine this project is
    // developed on: HONOR MagicBook Pro 14 2026 Ultra X7-358H (ZQC-P / ZhuqueC),
    // which the support catalog knows only by its offering code.
    //
    // The match names the model and its processor, and deliberately ignores the
    // CVersion platform code: C233 covers ZhuqueC, XuanwuC and JiguangC alike, so
    // keying on it handed a MagicBook 16 2026 (JGC-N, offering OFFE00421315) the
    // Pro 14 catalog - an Audio package from another codec that never raised the
    // installed version, and a BIOS 1.10 that belongs to a different board.
    // Every other machine resolves its own offering from the product tree.
    private static IReadOnlyList<string> KnownSupportOfferings(MachineIdentity machine)
    {
        var identifiers = machine.Identifiers
            .Append(machine.DeviceName)
            .Select(NormalizeIdentity)
            .ToHashSet(StringComparer.Ordinal);
        return (identifiers.Contains("ZQCP") || identifiers.Contains("ZHUQUEC"))
            && ProcessorIdentityTokens(machine.ProcessorName).Contains("358H")
            ? ["OFFE00461151"]
            : [];
    }

    private static string? KnownSupportDescription(MachineIdentity machine)
    {
        var identifiers = machine.Identifiers
            .Append(machine.DeviceName)
            .Select(NormalizeIdentity)
            .ToHashSet(StringComparer.Ordinal);
        return (identifiers.Contains("ZQCP") || identifiers.Contains("ZHUQUEC"))
            && ProcessorIdentityTokens(machine.ProcessorName).Contains("358H")
            ? "HONOR MagicBook Pro 14 2026 Ultra X7-358H (ZQC-P) ZhuqueC-7211T"
            : null;
    }

    private static async Task<(IReadOnlyList<string> Offerings, string? MatchedDescription)> ResolveSupportOfferingsAsync(
        SupportEndpoint endpoint,
        MachineIdentity machine,
        CancellationToken cancellationToken)
    {
        using var seriesDocument = await GetSupportJsonAsync(endpoint,
            "/ccpc/queryNewCommodityList/1000",
            new Dictionary<string, string>
            {
                ["productLevel"] = "lv3",
                ["productId"] = LaptopProductId
            }, cancellationToken);
        if (!TryProductList(seriesDocument.RootElement, out var series))
            return ([], null);

        var productIds = series.EnumerateArray()
            .Select(item => Text(item, "productId"))
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Cast<string>()
            .ToList();
        using var requestSlots = new SemaphoreSlim(SupportRequestConcurrency);
        var productTasks = productIds.Select(async productId =>
        {
            await requestSlots.WaitAsync(cancellationToken);
            try
            {
                using var productsDocument = await GetSupportJsonAsync(endpoint,
                    "/ccpc/queryNewCommodityList/1000",
                    new Dictionary<string, string>
                    {
                        ["productLevel"] = "lv5",
                        ["productId"] = productId
                    }, cancellationToken);
                if (!TryProductList(productsDocument.RootElement, out var productList))
                    return Array.Empty<SupportProduct>();
                return productList.EnumerateArray()
                    .Select(item => new SupportProduct(
                        Text(item, "offeringCode") ?? Text(item, "productId") ?? string.Empty,
                        string.Join(' ', new[]
                        {
                            Text(item, "displayName"), Text(item, "productName"),
                            Text(item, "backName"), Text(item, "keyword")
                        }.Where(value => !string.IsNullOrWhiteSpace(value)))))
                    .Where(product => !string.IsNullOrWhiteSpace(product.OfferingCode))
                    .ToArray();
            }
            finally
            {
                requestSlots.Release();
            }
        });
        var products = (await Task.WhenAll(productTasks)).SelectMany(items => items).ToList();

        var scored = products.Select(product => (Product: product, Score: ScoreProduct(product, machine)))
            .Where(item => item.Score >= 100)
            .OrderByDescending(item => item.Score)
            .ToList();
        if (scored.Count == 0)
            return ([], null);
        var bestScore = scored[0].Score;
        var topMatches = scored.Where(item => item.Score == bestScore).ToList();
        if (bestScore < 130 && topMatches.Count > 1 && ProcessorIdentityTokens(machine.ProcessorName).Count > 0)
        {
            bool conflictingVariants = topMatches.Select(m => (
                Discrete: ContainsDiscreteGpuHint(m.Product.Description),
                Uma: ContainsUmaHint(m.Product.Description),
                Cpu: ExtractCatalogCpuSignature(m.Product.Description)))
                .Distinct()
                .Count() > 1;
            if (conflictingVariants)
                return ([], null);
        }
        return (
            topMatches.Select(item => item.Product.OfferingCode)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            topMatches[0].Product.Description);
    }

    private static string ExtractCatalogCpuSignature(string description)
    {
        var norm = NormalizeIdentity(description).Replace("UITRA", "ULTRA", StringComparison.Ordinal);
        foreach (var tier in new[] { "ULTRAX9", "ULTRAX7", "ULTRA9", "ULTRA7", "ULTRA5", "I9", "I7", "I5", "I3", "RYZEN9", "RYZEN7", "RYZEN5" })
        {
            if (norm.Contains(tier, StringComparison.Ordinal))
                return tier;
        }
        var ryzenShort = ShortRyzenPattern().Match(description);
        return ryzenShort.Success ? ryzenShort.Value.ToUpperInvariant() : string.Empty;
    }

    internal static bool IsGenericMachineIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return true;
        var norm = NormalizeIdentity(value);
        if (norm.Length < 4)
            return true;
        if (norm is "HONOR" or "HONORMAGICBOOK" or "MAGICBOOK" or "HONORNOTEBOOK" or "NOTEBOOK"
            or "LAPTOP" or "PCCOMPUTER" or "COMPUTER" or "DEFAULTSTRING" or "TOBEFILLEDBYOEM" or "SYSTEMPRODUCTNAME")
            return true;
        return GenericCVersionPattern().IsMatch(norm) || GenericBiosRevisionPattern().IsMatch(norm);
    }

    internal static bool IsHardwareModelCode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;
        var trimmed = value.Trim();
        if (IsGenericMachineIdentifier(trimmed))
            return false;
        return !trimmed.Any(char.IsWhiteSpace)
            && (trimmed.Contains('-') || trimmed.Any(char.IsDigit));
    }

    internal static int ScoreProduct(SupportProduct product, MachineIdentity machine)
    {
        var productText = NormalizeIdentity(product.Description)
            .Replace("UITRA", "ULTRA", StringComparison.Ordinal);
        var score = 0;
        var machineHasHardwareCode = machine.Identifiers.Any(IsHardwareModelCode);
        var matchedHardwareCode = false;

        foreach (var identifier in machine.Identifiers)
        {
            if (IsGenericMachineIdentifier(identifier))
                continue;

            var trimmed = identifier.Trim();
            var normalized = NormalizeIdentity(trimmed);
            if (normalized.Length >= 4 && productText.Contains(normalized, StringComparison.Ordinal))
            {
                var hardwareCode = IsHardwareModelCode(trimmed);
                score = Math.Max(score, (hardwareCode ? 100 : 70) + Math.Min(normalized.Length, 20));
                if (hardwareCode)
                    matchedHardwareCode = true;
            }
            var wildcardMatch = WildcardModelPattern().Match(trimmed);
            if (wildcardMatch.Success)
            {
                var prefix = wildcardMatch.Groups[1].Value;
                var subPrefix = wildcardMatch.Groups[2].Value;
                if (Regex.IsMatch(
                    product.Description,
                    $@"(?<![A-Za-z0-9]){Regex.Escape(prefix)}-{Regex.Escape(subPrefix)}[A-Za-z0-9]+(?![A-Za-z0-9])",
                    RegexOptions.IgnoreCase))
                {
                    score = Math.Max(score, 95 + prefix.Length + subPrefix.Length);
                    matchedHardwareCode = true;
                }
            }
            else if (trimmed.EndsWith("-PCB", StringComparison.OrdinalIgnoreCase))
            {
                var boardModel = trimmed[..^4].TrimEnd('-');
                var boardNorm = NormalizeIdentity(boardModel);
                if (boardNorm.Length >= 4 && productText.Contains(boardNorm, StringComparison.Ordinal))
                {
                    score = Math.Max(score, 100 + Math.Min(boardNorm.Length, 20));
                    matchedHardwareCode = true;
                }
            }
        }
        if (score < 70 || (machineHasHardwareCode && !matchedHardwareCode))
            return 0;

        bool exactCpuMatched = false;
        foreach (var token in ProcessorIdentityTokens(machine.ProcessorName))
        {
            if (productText.Contains(token, StringComparison.Ordinal))
            {
                score += 30;
                exactCpuMatched = true;
            }
        }
        if (!exactCpuMatched && TryGetProcessorTierToken(machine.ProcessorName, out var cpuTier, out var opposingTiers))
        {
            if (MatchesCpuTier(product.Description, productText, cpuTier))
                score += 25;
            else if (opposingTiers.Any(t => MatchesCpuTier(product.Description, productText, t)))
                score -= 15;
        }

        bool productDiscrete = ContainsDiscreteGpuHint(product.Description);
        bool productUma = ContainsUmaHint(product.Description);
        if (machine.HasDiscreteGpu)
        {
            if (productDiscrete)
                score += 20;
            else if (productUma)
                score -= 30;
        }
        else
        {
            if (productUma && !productDiscrete)
                score += 20;
            else if (productDiscrete)
                score -= 30;
        }

        if (machine.MemoryGb > 0
            && Regex.IsMatch(product.Description, $@"(?<!\d){machine.MemoryGb}\s*G(?:B)?(?![A-Za-z0-9])", RegexOptions.IgnoreCase))
            score += 10;
        return score;
    }

    private static bool MatchesCpuTier(string rawDescription, string normalizedDescription, string tier)
    {
        if (normalizedDescription.Contains(tier, StringComparison.Ordinal))
            return true;
        return tier switch
        {
            "RYZEN9" => Regex.IsMatch(rawDescription, @"(?<![A-Za-z0-9])R9(?![A-Za-z0-9])", RegexOptions.IgnoreCase),
            "RYZEN7" => Regex.IsMatch(rawDescription, @"(?<![A-Za-z0-9])R7(?![A-Za-z0-9])", RegexOptions.IgnoreCase),
            "RYZEN5" => Regex.IsMatch(rawDescription, @"(?<![A-Za-z0-9])R5(?![A-Za-z0-9])", RegexOptions.IgnoreCase),
            _ => false
        };
    }

    private static bool TryGetProcessorTierToken(string processorName, out string tier, out string[] opposing)
    {
        var norm = NormalizeIdentity(processorName);
        foreach (var t in new[] { "ULTRA9", "ULTRA7", "ULTRA5" })
        {
            if (norm.Contains(t, StringComparison.Ordinal))
            {
                tier = t;
                opposing = new[] { "ULTRA9", "ULTRA7", "ULTRA5" }.Where(x => x != t).ToArray();
                return true;
            }
        }
        foreach (var t in new[] { "COREI9", "COREI7", "COREI5", "COREI3" })
        {
            var shortT = t.Replace("CORE", "", StringComparison.Ordinal);
            if (norm.Contains(shortT, StringComparison.Ordinal))
            {
                tier = shortT;
                opposing = new[] { "I9", "I7", "I5", "I3" }.Where(x => x != shortT).ToArray();
                return true;
            }
        }
        foreach (var t in new[] { "RYZEN9", "RYZEN7", "RYZEN5" })
        {
            if (norm.Contains(t, StringComparison.Ordinal))
            {
                tier = t;
                opposing = new[] { "RYZEN9", "RYZEN7", "RYZEN5" }.Where(x => x != t).ToArray();
                return true;
            }
        }
        tier = string.Empty;
        opposing = [];
        return false;
    }

    private static bool ContainsDiscreteGpuHint(string description)
        => description.Contains("独显", StringComparison.Ordinal)
        || description.Contains("HUNTER", StringComparison.OrdinalIgnoreCase)
        || description.Contains("RTX", StringComparison.OrdinalIgnoreCase)
        || description.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
        || description.Contains("GTX", StringComparison.OrdinalIgnoreCase)
        || description.Contains("GEFORCE", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsUmaHint(string description)
        => description.Contains("集显", StringComparison.Ordinal)
        || Regex.IsMatch(description, @"(?<![A-Za-z0-9])UMA(?![A-Za-z0-9])", RegexOptions.IgnoreCase);

    private static string NormalizeIdentity(string value)
        => NonAlphanumericPattern().Replace(value, string.Empty).ToUpperInvariant();

    private static IReadOnlyList<string> ProcessorIdentityTokens(string value)
        => ProcessorTokenPattern().Matches(value)
            .Select(match => NormalizeIdentity(match.Value))
            .Where(token => token.Length >= 4 && token.Any(char.IsLetter) && token.Any(char.IsDigit))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    internal static bool TryGetSupportCatalogList(JsonElement root, out JsonElement catalogList)
    {
        catalogList = default;
        return root.TryGetProperty("responseData", out var data)
            && data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("catalogList", out catalogList)
            && catalogList.ValueKind == JsonValueKind.Array
            && catalogList.GetArrayLength() > 0;
    }

    internal static bool TryGetSupportPolicyDetails(JsonElement root, out JsonElement details)
    {
        details = default;
        return root.TryGetProperty("responseData", out var data)
            && data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("detailList", out details)
            && details.ValueKind == JsonValueKind.Array;
    }

    private static List<SupportEndpoint> BuildUniqueEndpoints(params SupportEndpoint[] candidates)
    {
        var list = new List<SupportEndpoint>(candidates.Length);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            string key = $"{candidate.ApiUrl}|{candidate.MinimalParameters}";
            if (seen.Add(key))
                list.Add(candidate);
        }
        return list;
    }

    private static async Task<(
        IReadOnlyList<DriverComponent> Components,
        IReadOnlyList<DriverUpdate> Updates,
        IReadOnlyDictionary<int, string> AvailableVersions)> ReadSupportPackagesAsync(
        SupportEndpoint endpoint,
        IReadOnlyList<string> offeringCodes,
        IReadOnlyList<DriverComponent> installedComponents,
        CancellationToken cancellationToken)
    {
        var byId = installedComponents.ToDictionary(component => component.Id);
        var discovered = new Dictionary<int, DriverComponent>();
        var updates = new List<DriverUpdate>();
        var versions = new Dictionary<int, string>();
        foreach (var offeringCode in offeringCodes)
        {
            var catalogParams = new Dictionary<string, string>
            {
                ["knowTypeId"] = "63",
                ["orderType"] = "1",
                ["page"] = "1",
                ["pageSize"] = "100",
                ["offeringCode"] = offeringCode,
                ["cflag"] = "1"
            };
            JsonDocument? matchedCatalogDoc = null;
            JsonElement? matchedCatalogList = null;
            Exception? lastCatalogEx = null;
            foreach (var candidate in BuildUniqueEndpoints(SupportEndpoints[0], SupportEndpoints[1], endpoint))
            {
                try
                {
                    var doc = await GetSupportJsonAsync(candidate,
                        "/knowledgeBase/getKnowCatalog/1000", catalogParams, cancellationToken);
                    if (TryGetSupportCatalogList(doc.RootElement, out var list))
                    {
                        matchedCatalogDoc = doc;
                        matchedCatalogList = list;
                        lastCatalogEx = null;
                        break;
                    }
                    doc.Dispose();
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    lastCatalogEx = ex;
                }
            }
            using var ownedCatalogDocument = matchedCatalogDoc;
            if (matchedCatalogList is not { } catalogList)
            {
                if (lastCatalogEx is not null)
                    throw lastCatalogEx;
                continue;
            }

            var categories = catalogList.EnumerateArray()
                .Select(category => new SupportCategory(
                    Text(category, "knowTypeId") ?? string.Empty,
                    Text(category, "knowTypeName") ?? string.Empty))
                .Where(category => !string.IsNullOrWhiteSpace(category.Id)
                    && !IsPcManagerPackage(null, category.Name))
                .ToList();
            using var requestSlots = new SemaphoreSlim(SupportRequestConcurrency);
            var packageTasks = categories.Select(async category =>
            {
                await requestSlots.WaitAsync(cancellationToken);
                try
                {
                    var policyParams = new Dictionary<string, string>
                    {
                        ["knowTypeId"] = category.Id,
                        ["orderType"] = "1",
                        ["page"] = "1",
                        ["pageSize"] = "999",
                        ["offeringCode"] = offeringCode,
                        ["driverDown"] = "true",
                        ["cflag"] = "1"
                    };
                    foreach (var candidate in BuildUniqueEndpoints(
                        ChinesePackageEndpoint, ChinesePackageBackupEndpoint, SupportEndpoints[0], endpoint))
                    {
                        try
                        {
                            using var policyDocument = await GetSupportJsonAsync(candidate,
                                "/knowledgeBase/getServicePolicy/1000", policyParams, cancellationToken);
                            if (!TryGetSupportPolicyDetails(policyDocument.RootElement, out var details))
                                continue;

                            return details.EnumerateArray()
                                .Select(item =>
                                {
                                    var title = Text(item, "resourceTitle") ?? category.Name;
                                    var rawVersion = Text(item, "versionNumber") ?? string.Empty;
                                    return new SupportPackage(
                                        title,
                                        rawVersion,
                                        ExtractSupportVersion(rawVersion, title),
                                        Text(item, "downloadUrl") ?? string.Empty,
                                        Text(item, "updateTime"), category.Id, category.Name);
                                })
                                .Where(package => !string.IsNullOrWhiteSpace(package.Version)
                                    && !string.IsNullOrWhiteSpace(package.Url))
                                .ToArray();
                        }
                        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                        {
                            AppLog.Info($"Support policy fallback from {candidate.CountryCode} ({new Uri(candidate.ApiUrl).Host}): {FormatNetworkFailureReason(ex)}");
                        }
                    }
                    return Array.Empty<SupportPackage>();
                }
                finally
                {
                    requestSlots.Release();
                }
            });
            foreach (var package in (await Task.WhenAll(packageTasks)).SelectMany(items => items))
            {
                if (IsPcManagerPackage(package.Title, package.CategoryName))
                    continue;
                var id = SupportComponentId(package.Title, package.CategoryId, package.CategoryName);
                DriverComponent component;
                if (id > 0 && byId.TryGetValue(id, out var installed))
                {
                    if (!IsVendorCompatible(installed, package.Title))
                    {
                        AppLog.Info($"Skipping vendor-mismatched package '{package.Title}' for {installed.Name} ({installed.Provider})");
                        continue;
                    }
                    if (id == 23 && IsExcludedBiosPackage(package.Title, package.RawVersion, package.Version, installed.CurrentVersion))
                    {
                        AppLog.Info($"Skipping non-consumer/demo BIOS package '{package.Title}' ({package.Version}) for installed {installed.CurrentVersion}");
                        continue;
                    }
                    component = installed;
                }
                else
                {
                    if (id == 23 && IsExcludedBiosPackage(package.Title, package.RawVersion, package.Version, null))
                    {
                        AppLog.Info($"Skipping non-consumer/demo BIOS package '{package.Title}' ({package.Version})");
                        continue;
                    }
                    if (id <= 0)
                        id = StableSupportComponentId(package.CategoryId + "|" + package.Title);
                    var catalogItem = ComponentCatalog.FirstOrDefault(entry => entry.Id == id);
                    var (fallbackName, fallbackDisplay) = id switch
                    {
                        38 => ("OSD", "HONOR OSD"),
                        79 => ("ISH", "Intel ISH"),
                        80 => ("GNA", "Intel GNA"),
                        301 => ("NvGraphics", "NVIDIA Graphics"),
                        310 => ("AMDPSP", "AMD PSP"),
                        311 => ("AMDPMF", "AMD PMF"),
                        312 => ("AMDPPM", "AMD PPM"),
                        313 => ("AMDI2C", "AMD I2C"),
                        314 => ("AMDPEP", "AMD MicroPEP"),
                        315 => ("AMDGPIO", "AMD GPIO"),
                        316 => ("AMDSFH", "AMD Sensor Fusion Hub"),
                        317 => ("AMDACP", "AMD Audio CoProcessor"),
                        318 => ("AMDUSB", "AMD USB4 / Retimer"),
                        _ => (package.Title, package.CategoryName)
                    };
                    component = new DriverComponent(id, catalogItem?.Name ?? fallbackName,
                        catalogItem?.DisplayName ?? fallbackDisplay, "0", string.Empty,
                        NormalizeSupportTitle(package.Title, package.Version), catalogItem?.AppName);
                    discovered.TryAdd(id, component);
                }
                if (!versions.TryGetValue(id, out var known) || CompareVersions(package.Version, known) > 0)
                    versions[id] = package.Version;
                var isServiceRelease = id == 23
                    && $"{package.Title} {package.RawVersion}".Contains("(Service)", StringComparison.OrdinalIgnoreCase);
                updates.Add(new DriverUpdate(component, package.Version, string.Empty, package.Url, 0, null,
                    NormalizeReleaseDate(package.UpdateTime),
                    IsNewerVersion(package.Version, component.CurrentVersion),
                    NormalizeSupportTitle(package.Title, package.Version),
                    isServiceRelease));
            }
        }
        return (discovered.Values.ToList(), updates, versions);
    }

    private static async Task<JsonDocument> GetSupportJsonAsync(
        SupportEndpoint endpoint,
        string path,
        IReadOnlyDictionary<string, string> parameters,
        CancellationToken cancellationToken)
    {
        var allParameters = parameters.ToDictionary(item => item.Key, item => item.Value);
        allParameters["areaCode"] = endpoint.CountryCode;
        allParameters["langCode"] = endpoint.Language;
        if (!endpoint.MinimalParameters)
        {
            allParameters["channelCode"] = "HONOR";
            allParameters["countryCode"] = endpoint.CountryCode;
            allParameters["country"] = endpoint.CountryCode;
            allParameters["language"] = endpoint.Language;
            allParameters["siteCode"] = endpoint.SiteCode;
        }
        allParameters["jsonp"] = "callback";
        var query = string.Join('&', allParameters.Select(item =>
            $"{Uri.EscapeDataString(item.Key)}={Uri.EscapeDataString(item.Value)}"));
        var requestUri = new Uri($"{endpoint.ApiUrl}{path}?{query}");
        var jsonp = await ApplicationUpdateService.SendWithProxyFallbackAsync(
            requestUri,
            (client, token) => client.GetStringAsync(requestUri, token),
            Http,
            DirectHttp,
            cancellationToken,
            perAttemptTimeout: TimeSpan.FromSeconds(15));
        var start = jsonp.IndexOf('(');
        var end = jsonp.LastIndexOf(')');
        if (start < 0 || end <= start)
            throw new InvalidDataException("HONOR support returned invalid JSONP.");
        return JsonDocument.Parse(jsonp[(start + 1)..end]);
    }

    private static bool TryProductList(JsonElement root, out JsonElement productList)
    {
        productList = default;
        return Text(root, "responseCode") == "200"
            && root.TryGetProperty("responseData", out var data)
            && data.TryGetProperty("productList", out productList);
    }

    private static int StableSupportComponentId(string value)
    {
        uint hash = 2166136261;
        foreach (var character in value)
            hash = (hash ^ char.ToUpperInvariant(character)) * 16777619;
        return 1000 + (int)(hash % 1_000_000);
    }

    internal static int SupportComponentId(string title, string category, string categoryName)
    {
        var text = title + " " + categoryName;
        if (text.Contains("NvGraphics", StringComparison.OrdinalIgnoreCase)
            || (category == "633" && text.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))) return 301;
        if (text.Contains("Camera", StringComparison.OrdinalIgnoreCase)) return 76;
        if (text.Contains("ISST", StringComparison.OrdinalIgnoreCase)) return 65;
        if (text.Contains("IntelME", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Intel ME", StringComparison.OrdinalIgnoreCase)
            || HasWord(text, "CSME")) return 2;
        if (text.Contains("Monitor", StringComparison.OrdinalIgnoreCase)) return 41;
        if (text.Contains("AMDPSP", StringComparison.OrdinalIgnoreCase)) return 310;
        if (text.Contains("AMDPMF", StringComparison.OrdinalIgnoreCase)) return 311;
        if (text.Contains("AMDPPM", StringComparison.OrdinalIgnoreCase)) return 312;
        if (text.Contains("AMDI2C", StringComparison.OrdinalIgnoreCase)) return 313;
        if (text.Contains("AMDPEP", StringComparison.OrdinalIgnoreCase)) return 314;
        if (text.Contains("AMDGPIO", StringComparison.OrdinalIgnoreCase)) return 315;
        if (text.Contains("AMDSFH", StringComparison.OrdinalIgnoreCase)) return 316;
        if (text.Contains("AMDACP", StringComparison.OrdinalIgnoreCase) || HasWord(text, "ACP")) return 317;
        if (text.Contains("AMDUSB", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Retimer", StringComparison.OrdinalIgnoreCase)
            || HasWord(text, "Retime")) return 318;
        if (category != "631"
            && !text.Contains("AMDMEP", StringComparison.OrdinalIgnoreCase)
            && (text.Contains("MSFTMEP", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Microsoft MEP", StringComparison.OrdinalIgnoreCase)
                || HasWord(text, "MEP"))) return 78;
        if (text.Contains("SerialIO", StringComparison.OrdinalIgnoreCase)
            || text.Contains("Serial IO", StringComparison.OrdinalIgnoreCase)) return 4;
        if (text.Contains("VHID", StringComparison.OrdinalIgnoreCase)) return 88;
        if (text.Contains("DPTF", StringComparison.OrdinalIgnoreCase)) return 6;
        if (!text.Contains("AMDPPM", StringComparison.OrdinalIgnoreCase) && HasWord(text, "PPM")) return 55;
        if (HasWord(text, "TXT")) return 56;
        if (text.Contains("NPU", StringComparison.OrdinalIgnoreCase)
            || text.Contains("iVPU", StringComparison.OrdinalIgnoreCase)
            || text.Contains("AMDMEP", StringComparison.OrdinalIgnoreCase)
            || text.Contains("AMDIPU", StringComparison.OrdinalIgnoreCase)) return 74;
        if (text.Contains("NFC", StringComparison.OrdinalIgnoreCase)) return 52;
        if (text.Contains("iPMT", StringComparison.OrdinalIgnoreCase)) return 73;
        if (text.Contains("VDisplay", StringComparison.OrdinalIgnoreCase)) return 87;
        if (text.Contains("WDT", StringComparison.OrdinalIgnoreCase)) return 12;
        if (category == "638" || HasWord(text, "OSD")) return 38;
        if (HasWord(text, "ISH") || text.Contains("Integrated Sensor", StringComparison.OrdinalIgnoreCase)) return 79;
        if (HasWord(text, "GNA")) return 80;
        if (category == "631") return 1;
        if (category == "633") return 3;
        if (category == "634") return 15;
        if (category == "635") return 16;
        if (category == "637") return 18;
        if (category == "639") return 14;
        if (category == "6310") return 23;
        return 0;
    }

    internal static bool IsExcludedBiosPackage(
        string? title,
        string? rawVersion,
        string normalizedVersion,
        string? installedBiosVersion)
    {
        var combined = $"{title} {rawVersion}";
        if (combined.Contains("门店", StringComparison.Ordinal)
            || combined.Contains("演示", StringComparison.Ordinal)
            || combined.Contains("demo", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("factory", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("engineering", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("debug", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("C735", StringComparison.OrdinalIgnoreCase))
            return true;

        var availParts = VersionParts(normalizedVersion);
        if (availParts.Length > 0 && availParts[0] >= 8)
        {
            var instParts = string.IsNullOrWhiteSpace(installedBiosVersion) || installedBiosVersion == "0"
                ? []
                : VersionParts(installedBiosVersion);
            if (instParts.Length == 0 || instParts[0] < 8)
                return true;
        }
        return false;
    }

    internal static bool IsVendorCompatible(DriverComponent installed, string? packageTitle)
    {
        if (installed.CurrentVersion == "0" || string.IsNullOrWhiteSpace(packageTitle))
            return true;
        if (installed.Id is not (1 or 3 or 14 or 15 or 16 or 18 or 76))
            return true;

        var packageVendor = DetectPackageVendor(packageTitle);
        var installedVendor = DetectInstalledVendor(installed);
        if (packageVendor is null || installedVendor is null)
            return true;
        return string.Equals(packageVendor, installedVendor, StringComparison.Ordinal);
    }

    private static string? DetectPackageVendor(string title)
    {
        if (title.Contains("Intel", StringComparison.OrdinalIgnoreCase)) return "INTEL";
        if (title.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Atheros", StringComparison.OrdinalIgnoreCase)) return "QUALCOMM";
        if (title.Contains("Realtek", StringComparison.OrdinalIgnoreCase)
            || HasWord(title, "RTK")) return "REALTEK";
        if (title.Contains("MediaTek", StringComparison.OrdinalIgnoreCase)
            || HasWord(title, "MTK")) return "MEDIATEK";
        if (title.Contains("AMD", StringComparison.OrdinalIgnoreCase)
            || title.Contains("Radeon", StringComparison.OrdinalIgnoreCase)) return "AMD";
        if (title.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
            || title.Contains("NvGraphics", StringComparison.OrdinalIgnoreCase)) return "NVIDIA";
        if (title.Contains("Senary", StringComparison.OrdinalIgnoreCase)) return "SENARY";
        if (title.Contains("Conexant", StringComparison.OrdinalIgnoreCase)) return "CONEXANT";
        return null;
    }

    private static string? DetectInstalledVendor(DriverComponent installed)
    {
        var id = installed.DeviceId ?? string.Empty;
        var provider = installed.Provider ?? string.Empty;
        var name = installed.DeviceName ?? string.Empty;
        var all = $"{id} {provider} {name}";

        if (id.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase)
            || id.Contains("VID_8087", StringComparison.OrdinalIgnoreCase)
            || all.Contains("Intel", StringComparison.OrdinalIgnoreCase))
            return "INTEL";
        if (id.Contains("VEN_17CB", StringComparison.OrdinalIgnoreCase)
            || id.Contains("VEN_168C", StringComparison.OrdinalIgnoreCase)
            || id.Contains("VID_0CF3", StringComparison.OrdinalIgnoreCase)
            || all.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase)
            || all.Contains("Atheros", StringComparison.OrdinalIgnoreCase))
            return "QUALCOMM";
        if (id.Contains("VEN_10EC", StringComparison.OrdinalIgnoreCase)
            || id.Contains("VID_0BDA", StringComparison.OrdinalIgnoreCase)
            || all.Contains("Realtek", StringComparison.OrdinalIgnoreCase))
            return "REALTEK";
        if (id.Contains("VEN_14C3", StringComparison.OrdinalIgnoreCase)
            || id.Contains("VID_0E8D", StringComparison.OrdinalIgnoreCase)
            || all.Contains("MediaTek", StringComparison.OrdinalIgnoreCase))
            return "MEDIATEK";
        if (id.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase)
            || id.Contains("VEN_1022", StringComparison.OrdinalIgnoreCase)
            || all.Contains("AMD", StringComparison.OrdinalIgnoreCase)
            || all.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
            return "AMD";
        if (id.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase)
            || all.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            return "NVIDIA";
        if (id.Contains("VEN_14F1", StringComparison.OrdinalIgnoreCase)
            || all.Contains("Senary", StringComparison.OrdinalIgnoreCase))
            return "SENARY";
        if (all.Contains("Conexant", StringComparison.OrdinalIgnoreCase))
            return "CONEXANT";
        return null;
    }

    internal static string ExtractSupportVersion(string? rawVersion, string? title)
    {
        var raw = rawVersion?.Trim() ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(raw) && !raw.StartsWith('.'))
        {
            var normalized = NormalizeSupportVersion(raw);
            if (DottedVersionPattern().IsMatch(normalized) || string.IsNullOrWhiteSpace(title))
                return normalized;
            var fromTitle = NormalizeSupportVersion(title);
            return DottedVersionPattern().IsMatch(fromTitle) ? fromTitle : normalized;
        }
        return NormalizeSupportVersion(!string.IsNullOrWhiteSpace(title) ? title : raw);
    }

    internal static string NormalizeSupportVersion(string value)
    {
        // A title can carry more than one dotted number ("Chipset 10.1.56.27 for
        // Win11 23.2"), so take the most detailed one instead of the last one, which
        // is usually an operating system or revision suffix.
        var dotted = DottedVersionPattern().Matches(value)
            .Select(match => match.Value)
            .OrderByDescending(match => match.Count(character => character == '.'))
            .FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(dotted))
            return dotted;
        var numeric = LongNumberPattern().Matches(value)
            .Select(match => match.Value)
            .LastOrDefault();
        return string.IsNullOrWhiteSpace(numeric) ? value.Trim() : numeric;
    }

    private static string? NormalizeReleaseDate(string? value)
        => DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date)
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;

    private static string NormalizeSupportTitle(string title, string version)
    {
        var normalized = FirmwareSuffixPattern().Replace(title, string.Empty).Trim(' ', '_');
        if (!string.IsNullOrWhiteSpace(version))
        {
            normalized = Regex.Replace(
                normalized, @"[\s_]*" + Regex.Escape(version) + @"\s*$", string.Empty,
                RegexOptions.IgnoreCase).Trim(' ', '_');
        }
        return normalized;
    }

    private static MachineIdentity ReadMachineIdentity(bool hasDiscreteGpu = false)
    {
        using var honorKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\HONOR\BIOS");
        using var huaweiKey = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Huawei\BIOS");
        var deviceName = Convert.ToString(honorKey?.GetValue("DeviceTypeEx"))
            ?? Convert.ToString(huaweiKey?.GetValue("DeviceTypeEx"));
        var cVersion = Convert.ToString(honorKey?.GetValue("CVersion"))
            ?? Convert.ToString(huaweiKey?.GetValue("CVersion"));
        var identifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        AddIdentity(identifiers, deviceName);
        AddIdentity(identifiers, cVersion);

        using var systemSearcher = new ManagementObjectSearcher(
            "SELECT Model, SystemFamily, SystemSKUNumber, TotalPhysicalMemory FROM Win32_ComputerSystem");
        using var systemResults = systemSearcher.Get();
        var system = systemResults.Cast<ManagementObject>().FirstOrDefault();
        var systemModel = Convert.ToString(system?["Model"]);
        var systemSku = Convert.ToString(system?["SystemSKUNumber"]);
        AddIdentity(identifiers, systemModel);
        AddIdentity(identifiers, Convert.ToString(system?["SystemFamily"]));
        AddIdentity(identifiers, systemSku);

        using var productSearcher = new ManagementObjectSearcher(
            "SELECT Name, Version, SKUNumber FROM Win32_ComputerSystemProduct");
        using var productResults = productSearcher.Get();
        foreach (var product in productResults.Cast<ManagementObject>())
        {
            AddIdentity(identifiers, Convert.ToString(product["Name"]));
            AddIdentity(identifiers, Convert.ToString(product["Version"]));
            AddIdentity(identifiers, Convert.ToString(product["SKUNumber"]));
        }

        using var boardSearcher = new ManagementObjectSearcher("SELECT Product FROM Win32_BaseBoard");
        using var boardResults = boardSearcher.Get();
        foreach (var board in boardResults.Cast<ManagementObject>())
        {
            var boardProduct = Convert.ToString(board["Product"]);
            AddIdentity(identifiers, boardProduct);
            if (!string.IsNullOrWhiteSpace(boardProduct))
            {
                var trimmedBoard = boardProduct.Trim();
                if (trimmedBoard.EndsWith("-PCB", StringComparison.OrdinalIgnoreCase))
                    AddIdentity(identifiers, trimmedBoard[..^4].TrimEnd('-'));
            }
        }

        if (string.IsNullOrWhiteSpace(deviceName))
            deviceName = systemModel ?? Convert.ToString(Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", "HONOR"));
        if (string.IsNullOrWhiteSpace(cVersion))
            cVersion = systemSku ?? Convert.ToString(Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemSKU", string.Empty));
        using var cpuSearcher = new ManagementObjectSearcher("SELECT Name FROM Win32_Processor");
        using var cpuResults = cpuSearcher.Get();
        var processor = cpuResults.Cast<ManagementObject>()
            .Select(item => Convert.ToString(item["Name"]))
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;
        _ = ulong.TryParse(Convert.ToString(system?["TotalPhysicalMemory"]), out var memoryBytes);
        return new MachineIdentity(
            string.IsNullOrWhiteSpace(deviceName) ? "HONOR" : deviceName,
            cVersion ?? string.Empty,
            processor,
            (int)Math.Round(memoryBytes / 1024d / 1024d / 1024d),
            identifiers.ToList(),
            hasDiscreteGpu);
    }

    private static string? ReadWmiComputerSystemModel()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Model FROM Win32_ComputerSystem");
            using var results = searcher.Get();
            var model = results.Cast<ManagementObject>()
                .Select(item => Convert.ToString(item["Model"])?.Trim())
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)
                    && !value.Equals("To be filled by O.E.M.", StringComparison.OrdinalIgnoreCase)
                    && !value.Equals("Default string", StringComparison.OrdinalIgnoreCase));
            return model;
        }
        catch
        {
            return null;
        }
    }

    private static void AddIdentity(ISet<string> identifiers, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;
        var trimmed = value.Trim();
        if (!IsGenericMachineIdentifier(trimmed))
            identifiers.Add(trimmed);
    }

    internal static Uri GetDownloadUrl(string baseUrl)
    {
        var builder = new UriBuilder(baseUrl) { Scheme = Uri.UriSchemeHttps, Port = -1 };
        var extension = Path.GetExtension(builder.Path);
        if (string.IsNullOrWhiteSpace(extension)
            && (MatchesHostOrSubdomain(builder.Host, "hihonorcloud.com")
                || MatchesHostOrSubdomain(builder.Host, "hihonorcdn.com")
                || MatchesHostOrSubdomain(builder.Host, "hicloud.com")
                || MatchesHostOrSubdomain(builder.Host, "dbankcloud.com")
                || MatchesHostOrSubdomain(builder.Host, "dbankcloud.ru")
                || MatchesHostOrSubdomain(builder.Host, "dbankcloud.cn")
                || MatchesHostOrSubdomain(builder.Host, "dbankcdn.com")
                || MatchesHostOrSubdomain(builder.Host, "dbankcdn.ru")))
            builder.Path = builder.Path.TrimEnd('/') + "/full/update.zip";
        return builder.Uri;
    }

    private static void ExtractSafely(string archivePath, string destinationDirectory)
    {
        var destinationRoot = Path.GetFullPath(destinationDirectory) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            var destinationPath = Path.GetFullPath(Path.Combine(destinationDirectory, entry.FullName));
            if (!destinationPath.StartsWith(destinationRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The driver package contains an unsafe path.");
            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destinationPath);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            entry.ExtractToFile(destinationPath, overwrite: true);
        }
    }

    private static void ExtractNestedArchivesSafely(string rootDirectory)
    {
        var extracted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var depth = 0; depth < 4; depth++)
        {
            var archives = Directory.GetFiles(rootDirectory, "*.zip", SearchOption.AllDirectories)
                .Where(path => extracted.Add(Path.GetFullPath(path)))
                .ToArray();
            if (archives.Length == 0)
                return;
            foreach (var archive in archives)
            {
                var destination = Path.Combine(Path.GetDirectoryName(archive)!,
                    Path.GetFileNameWithoutExtension(archive));
                Directory.CreateDirectory(destination);
                ExtractSafely(archive, destination);
            }
        }
    }

    private static void VerifyInstallerSignature(string path, bool requireHonorPublisher)
    {
        if (!WinTrust.IsSignatureValid(path))
            throw new InvalidDataException(L.T(
                "Цифровая подпись установщика недействительна.",
                "The installer digital signature is invalid.",
                "安装程序数字签名无效。"));

#pragma warning disable SYSLIB0057 // Needed to read the signer of an already WinVerifyTrust-validated file.
        using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
        var subject = certificate.Subject;
        if (requireHonorPublisher
            && !subject.Contains("Honor Device", StringComparison.OrdinalIgnoreCase)
            && !subject.Contains("Huawei", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(L.T(
                "Установщик подписан неизвестным издателем.",
                "The installer is signed by an unknown publisher.",
                "安装程序由未知发布者签名。"));
    }

    // Matches a device name.  Short keywords are matched as whole words, because as
    // a plain substring they hit unrelated devices: "npu" occurs inside "Microsoft
    // Input Configuration Device", which used to be reported as the installed
    // neural processor and made every NPU package look like an update.
    private static bool Has(PnpDriver driver, string value)
        => value.Length <= 4 && value.All(char.IsLetterOrDigit)
            ? HasWord(driver.DeviceName, value)
            : driver.DeviceName.Contains(value, StringComparison.OrdinalIgnoreCase);

    private static bool HasWord(string text, string value)
    {
        for (var index = text.IndexOf(value, StringComparison.OrdinalIgnoreCase);
             index >= 0;
             index = text.IndexOf(value, index + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = index + value.Length;
            if ((index == 0 || !char.IsLetterOrDigit(text[index - 1]))
                && (end == text.Length || !char.IsLetterOrDigit(text[end])))
                return true;
        }
        return false;
    }

    private static bool IdHas(PnpDriver driver, string value)
        => driver.DeviceId.Contains(value, StringComparison.OrdinalIgnoreCase);

    private static bool ClassIs(PnpDriver driver, string value)
        => driver.DeviceClass.Equals(value, StringComparison.OrdinalIgnoreCase);

    private static bool IsGenericProvider(PnpDriver driver)
        => string.IsNullOrWhiteSpace(driver.Provider)
        || driver.Provider.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)
        || driver.Provider.Contains("Standard", StringComparison.OrdinalIgnoreCase);

    private static bool IsDisplayAdapter(PnpDriver driver, string vendorId)
        => (ClassIs(driver, "DISPLAY") || Has(driver, "graphics") || Has(driver, "arc(tm)") || Has(driver, "radeon"))
        && IdHas(driver, vendorId)
        && !IsGenericProvider(driver);

    private static string FingerprintPackageType(PnpDriver driver)
    {
        var match = VidPidPattern().Match(driver.DeviceId);
        return match.Success ? match.Value.ToUpperInvariant() : string.Empty;
    }

    internal static int CompareVersions(string left, string right)
    {
        var a = VersionParts(left);
        var b = VersionParts(right);
        for (var index = 0; index < Math.Max(a.Length, b.Length); index++)
        {
            var av = index < a.Length ? a[index] : 0;
            var bv = index < b.Length ? b[index] : 0;
            if (av != bv)
                return av.CompareTo(bv);
        }
        return a.Length > 0 && b.Length > 0
            ? 0
            : string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
    }

    // Reports an update only when the offered version can honestly be compared with
    // what Windows reports for the installed driver.  Anything else - an undetected
    // component, a build date against a driver version, two unrelated numbering
    // schemes - is left alone rather than announced as an update that then refuses
    // to install.
    internal static bool IsNewerVersion(string available, string installed)
        => IsComparableVersion(available, installed) && CompareVersions(available, installed) > 0;

    internal static bool IsComparableVersion(string available, string installed)
    {
        if (string.IsNullOrWhiteSpace(available) || string.IsNullOrWhiteSpace(installed)
            || installed == "0")
            return false;

        // The support site often exposes a package build date (for example
        // 20260619), while Windows reports the actual driver version
        // (for example 10.18.26100.3). These values are not comparable.
        if (IsDateCode(available) != IsDateCode(installed))
            return false;

        var availableParts = VersionParts(available);
        var installedParts = VersionParts(installed);
        if (availableParts.Length == 0 || installedParts.Length == 0)
            return false;

        // A package numbered "2.5" says nothing about a driver numbered
        // "10.1.19627.8492"; comparing those digit by digit only invents updates.
        return Math.Abs(availableParts.Length - installedParts.Length) <= 1;
    }

    private static bool IsDateCode(string value) => DateCodePattern().IsMatch(value);

    private static int[] VersionParts(string value)
        => NumberPattern().Matches(value)
            .Select(match => int.TryParse(match.Value, out var part) ? part : 0)
            .ToArray();

    private static System.Management.EnumerationOptions ForwardOnly() => new()
    {
        Rewindable = false,
        ReturnImmediately = true,
        BlockSize = 64
    };

    [GeneratedRegex("[^A-Za-z0-9]")]
    private static partial Regex NonAlphanumericPattern();

    [GeneratedRegex(@"^([A-Za-z]{2,6})-([A-Za-z]?)X{2,3}[A-Za-z]?(?:-PCB)?$", RegexOptions.IgnoreCase)]
    private static partial Regex WildcardModelPattern();

    [GeneratedRegex(@"\b[A-Za-z0-9]*\d[A-Za-z0-9-]{2,}\b")]
    private static partial Regex ProcessorTokenPattern();

    [GeneratedRegex(@"\d+(?:\.\d+)+")]
    private static partial Regex DottedVersionPattern();

    [GeneratedRegex(@"\d{6,}")]
    private static partial Regex LongNumberPattern();

    [GeneratedRegex(@"\d+")]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"^20\d{6}$")]
    private static partial Regex DateCodePattern();

    [GeneratedRegex(@"[\s_]*Firmware\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex FirmwareSuffixPattern();

    [GeneratedRegex("VID_[0-9A-F]{4}&PID_[0-9A-F]{4}", RegexOptions.IgnoreCase)]
    private static partial Regex VidPidPattern();

    [GeneratedRegex(@"^C\d{2,4}(?:R\d+)?$", RegexOptions.IgnoreCase)]
    private static partial Regex GenericCVersionPattern();

    [GeneratedRegex(@"^M\d{4}$", RegexOptions.IgnoreCase)]
    private static partial Regex GenericBiosRevisionPattern();

    [GeneratedRegex(@"(?<![A-Za-z0-9])R[579](?![A-Za-z0-9])", RegexOptions.IgnoreCase)]
    private static partial Regex ShortRyzenPattern();

    private static string? Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) ? value.ToString() : null;

    private static bool TryInt(JsonElement element, string name, out int value)
        => int.TryParse(Text(element, name), out value);

    internal sealed record PnpDriver(
        string DeviceName,
        string DeviceId,
        string Version,
        string Provider,
        string DeviceClass);
    internal sealed record MachineIdentity(
        string DeviceName,
        string CVersion,
        string ProcessorName,
        int MemoryGb,
        IReadOnlyList<string> Identifiers,
        bool HasDiscreteGpu = false);
    private sealed record SupportEndpoint(
        string ApiUrl,
        string CountryCode,
        string Language,
        string SiteCode,
        bool MinimalParameters = false);
    internal sealed record SupportProduct(string OfferingCode, string Description);
    private sealed record SupportCategory(string Id, string Name);
    private sealed record SupportPackage(
        string Title,
        string RawVersion,
        string Version,
        string Url,
        string? UpdateTime,
        string CategoryId,
        string CategoryName);
    private sealed record CatalogItem(int Id, string Name, string DisplayName, string? AppName = null);

    private static readonly SupportEndpoint[] SupportEndpoints =
    [
        new("https://selfservice-ap.honor.com/ccpcmd/services/dispatch/secured/CCPC/EN", "UZ", "ru", "ru_UZ_X"),
        new("https://selfservice-eu.honor.com/ccpcmd/services/dispatch/secured/CCPC/EN", "GB", "en", "en_GB_X"),
        new("https://selfservice-cn.honor.com/ccpcmd/services/dispatch/secured/CCPC/EN", "CN", "zh_cn", "zh_CN_X"),
        new("https://selfservice-cn.hihonor.com/ccpcmd/services/dispatch/secured/CCPC/EN", "CN", "zh_cn", "zh_CN_X")
    ];

    private static readonly SupportEndpoint ChinesePackageEndpoint = new(
        "https://selfservice-cn.honor.com/ccpcmd/services/dispatch/secured/CCPC/EN",
        "CN", "zh-cn", string.Empty, MinimalParameters: true);

    private static readonly SupportEndpoint ChinesePackageBackupEndpoint = new(
        "https://selfservice-cn.hihonor.com/ccpcmd/services/dispatch/secured/CCPC/EN",
        "CN", "zh-cn", string.Empty, MinimalParameters: true);

    private static readonly CatalogItem[] ComponentCatalog =
    [
        new(1, "Chipset", "Chipset"),
        new(2, "ME", "Intel Management Engine"),
        new(3, "Graphics", "Graphics"),
        new(4, "SerialIO", "Serial IO"),
        new(6, "DPTF", "Platform framework"),
        new(12, "WDT", "Watchdog"),
        new(14, "Audio", "Audio"),
        new(15, "WiFi", "Wi-Fi"),
        new(16, "BT", "Bluetooth"),
        new(18, "EgisFingerPrint", "Fingerprint"),
        new(23, "BIOS", "BIOS"),
        new(38, "OSD", "HONOR OSD"),
        new(41, "Monitor", "Monitor"),
        new(52, "NFC", "NFC"),
        new(55, "PPM", "Intel PPM"),
        new(56, "TXT", "Intel TXT"),
        new(65, "ISST", "Intel Smart Sound"),
        new(73, "iPMT", "Intel PMT"),
        new(74, "NPU", "Intel NPU"),
        new(76, "LuxvisionsCameraDrv", "Camera", "HonorCamera"),
        new(78, "MEP", "Windows Studio Effects"),
        new(87, "VDisplay", "Virtual Display"),
        new(88, "VHID", "Virtual HID"),
        new(310, "AMDPSP", "AMD PSP"),
        new(311, "AMDPMF", "AMD PMF"),
        new(312, "AMDPPM", "AMD PPM"),
        new(313, "AMDI2C", "AMD I2C"),
        new(314, "AMDPEP", "AMD MicroPEP"),
        new(315, "AMDGPIO", "AMD GPIO"),
        new(316, "AMDSFH", "AMD Sensor Fusion Hub"),
        new(317, "AMDACP", "AMD Audio CoProcessor"),
        new(318, "AMDUSB", "AMD USB4 / Retimer")
    ];

    private sealed class VersionPartComparer : IComparer<int[]>
    {
        internal static readonly VersionPartComparer Instance = new();
        public int Compare(int[]? x, int[]? y)
        {
            x ??= [];
            y ??= [];
            for (var index = 0; index < Math.Max(x.Length, y.Length); index++)
            {
                var difference = (index < x.Length ? x[index] : 0).CompareTo(index < y.Length ? y[index] : 0);
                if (difference != 0)
                    return difference;
            }
            return 0;
        }
    }
}

internal static class WinTrust
{
    private static readonly Guid ActionGenericVerifyV2 = new("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");

    internal static bool IsSignatureValid(string filePath)
    {
        var fileInfo = new WinTrustFileInfo(filePath);
        var data = new WinTrustData(fileInfo);
        try
        {
            return WinVerifyTrust(IntPtr.Zero, ActionGenericVerifyV2, data) == 0;
        }
        finally
        {
            data.Dispose();
            fileInfo.Dispose();
        }
    }

    [DllImport("wintrust.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern uint WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid actionId,
        WinTrustData data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private sealed class WinTrustFileInfo : IDisposable
    {
        private readonly uint StructSize = (uint)Marshal.SizeOf<WinTrustFileInfo>();
        private IntPtr FilePath;
        private readonly IntPtr FileHandle = IntPtr.Zero;
        private readonly IntPtr KnownSubject = IntPtr.Zero;

        internal WinTrustFileInfo(string path) => FilePath = Marshal.StringToCoTaskMemUni(path);

        public void Dispose()
        {
            if (FilePath != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(FilePath);
                FilePath = IntPtr.Zero;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private sealed class WinTrustData : IDisposable
    {
        private readonly uint StructSize = (uint)Marshal.SizeOf<WinTrustData>();
        private readonly IntPtr PolicyCallbackData = IntPtr.Zero;
        private readonly IntPtr SIPClientData = IntPtr.Zero;
        private readonly uint UIChoice = 2;
        private readonly uint RevocationChecks = 0;
        private readonly uint UnionChoice = 1;
        private IntPtr FileInfoPtr;
        private readonly uint StateAction = 0;
        private readonly IntPtr StateData = IntPtr.Zero;
        private readonly string? URLReference = null;
        private readonly uint ProviderFlags = 0x00000040;
        private readonly uint UIContext = 0;

        internal WinTrustData(WinTrustFileInfo fileInfo)
        {
            FileInfoPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustFileInfo>());
            Marshal.StructureToPtr(fileInfo, FileInfoPtr, false);
        }

        public void Dispose()
        {
            if (FileInfoPtr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(FileInfoPtr);
                FileInfoPtr = IntPtr.Zero;
            }
        }
    }
}
