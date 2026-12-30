using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace MagicTray;

internal enum AppBuildFlavor
{
    Standalone = 0,
    Lite = 1
}

internal sealed record ApplicationUpdate(
    Version Version,
    Uri DownloadUrl,
    Uri ReleasePageUrl,
    long Size,
    string? Sha256,
    AppBuildFlavor Flavor = AppBuildFlavor.Standalone,
    string AssetName = ApplicationUpdateService.StandaloneAssetName);

internal sealed record ApplicationUpdateCheck(
    Version? LatestVersion,
    ApplicationUpdate? Update,
    ApplicationUpdate? StandaloneRelease = null,
    ApplicationUpdate? LiteRelease = null);

internal sealed class ApplicationUpdateService
{
    /// <summary>Аргумент запуска новой сборки: подождать выхода прежнего процесса.</summary>
    internal const string RestartArgument = "--restart-after";

    internal const string StandaloneAssetName = "MagicTray.exe";
    internal const string LiteAssetName = "MagicTray-lite-net10.exe";
    internal const string DotNet10DesktopRuntimeDownloadUrl = "https://dotnet.microsoft.com/download/dotnet/10.0";
    internal const string DotNet10WingetPackageId = "Microsoft.DotNet.DesktopRuntime.10";

    private const string BackupSuffix = ".old";
    private const long LiteMaxExecutableBytes = 15L * 1024 * 1024;

    private static readonly Uri LatestReleaseApi =
        new("https://api.github.com/repos/Beskrov/MagicTray/releases/latest");

    private static readonly Uri LatestReleaseWebUrl =
        new("https://github.com/Beskrov/MagicTray/releases/latest");

    private static readonly HttpClient Http = CreateHttpClient(useProxy: true);
    private static readonly HttpClient DirectHttp = CreateHttpClient(useProxy: false);
    private static readonly HttpClient RedirectProbeHttp = CreateRedirectProbeHttpClient(useProxy: true);
    private static readonly HttpClient DirectRedirectProbeHttp = CreateRedirectProbeHttpClient(useProxy: false);

    internal static bool HasSystemProxyFor(Uri uri)
    {
        try
        {
            var proxy = HttpClient.DefaultProxy;
            if (proxy is null || proxy.IsBypassed(uri))
                return false;
            var proxyUri = proxy.GetProxy(uri);
            return proxyUri is not null && !Uri.Equals(proxyUri, uri);
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsProxyFallbackTrigger(Exception ex, CancellationToken callerToken)
        => !callerToken.IsCancellationRequested
           && (ex is HttpRequestException or TaskCanceledException or TimeoutException);

    internal static async Task<T> SendWithProxyFallbackAsync<T>(
        Uri targetUri,
        Func<HttpClient, CancellationToken, Task<T>> operation,
        HttpClient proxyClient,
        HttpClient directClient,
        CancellationToken callerToken,
        TimeSpan? perAttemptTimeout = null)
    {
        async Task<T> InvokeAsync(HttpClient client)
        {
            if (!perAttemptTimeout.HasValue)
                return await operation(client, callerToken);

            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
            attemptCts.CancelAfter(perAttemptTimeout.Value);
            return await operation(client, attemptCts.Token);
        }

        try
        {
            return await InvokeAsync(proxyClient);
        }
        catch (Exception ex) when (HasSystemProxyFor(targetUri) && IsProxyFallbackTrigger(ex, callerToken))
        {
            AppLog.Info($"HTTP request to {targetUri.Host} via system proxy failed ({ex.Message}); retrying direct without proxy.");
            return await InvokeAsync(directClient);
        }
    }

    internal static bool IsValidSha256Hex(string? value)
        => !string.IsNullOrWhiteSpace(value)
           && value.Length == 64
           && value.All(Uri.IsHexDigit);

    internal static bool IsTrustedReleaseUri(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri)
            return false;
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        string host = uri.Host;
        return string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "api.github.com", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    internal static string UpdateRoot => Path.Combine(AppPaths.DataDir, "AppUpdates");

    internal Version CurrentVersion =>
        Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);

    internal static AppBuildFlavor CurrentBuildFlavor => DetectCurrentBuildFlavor();

    internal static AppBuildFlavor ClassifyBuildFlavor(string? runtimeDirectory, long? executableSizeBytes)
    {
        if (!string.IsNullOrWhiteSpace(runtimeDirectory)
            && runtimeDirectory.Contains("Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase))
        {
            return AppBuildFlavor.Lite;
        }

        if (executableSizeBytes is > 0 and < LiteMaxExecutableBytes)
            return AppBuildFlavor.Lite;

        return AppBuildFlavor.Standalone;
    }

    private static AppBuildFlavor DetectCurrentBuildFlavor()
    {
        string? runtimeDir = null;
        try { runtimeDir = RuntimeEnvironment.GetRuntimeDirectory(); } catch { }

        long? exeSize = null;
        try
        {
            var path = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(path)
                && string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase)
                && File.Exists(path))
            {
                exeSize = new FileInfo(path).Length;
            }
        }
        catch { }

        return ClassifyBuildFlavor(runtimeDir, exeSize);
    }

    internal static bool HasDotNet10DesktopInDirectory(string? dotnetRoot, out string? foundVersion)
    {
        foundVersion = null;
        if (string.IsNullOrWhiteSpace(dotnetRoot))
            return false;

        try
        {
            string desktopRoot = Path.Combine(dotnetRoot, "shared", "Microsoft.WindowsDesktop.App");
            if (!Directory.Exists(desktopRoot))
                return false;

            Version? best = null;
            string? bestName = null;
            foreach (var dir in Directory.GetDirectories(desktopRoot))
            {
                string name = Path.GetFileName(dir);
                if (!TryParseVersion(name, out var ver) || ver.Major != 10)
                    continue;
                if (!File.Exists(Path.Combine(dir, "System.Windows.Forms.dll"))
                    && !File.Exists(Path.Combine(dir, "Microsoft.WindowsDesktop.App.deps.json")))
                    continue;

                if (best is null || ver > best)
                {
                    best = ver;
                    bestName = name;
                }
            }

            if (bestName is not null)
            {
                foundVersion = bestName;
                return true;
            }
        }
        catch { }

        return false;
    }

    internal static bool IsDotNet10DesktopRuntimeInstalled(out string? foundVersion)
    {
        foundVersion = null;

        try
        {
            string? runtimeDir = RuntimeEnvironment.GetRuntimeDirectory();
            if (!string.IsNullOrWhiteSpace(runtimeDir)
                && runtimeDir.Contains("Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase))
            {
                string trimmed = runtimeDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string candidateRoot = Path.GetFullPath(Path.Combine(trimmed, "..", "..", ".."));
                if (HasDotNet10DesktopInDirectory(candidateRoot, out foundVersion))
                    return true;
            }
        }
        catch { }

        string? envRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (HasDotNet10DesktopInDirectory(envRoot, out foundVersion))
            return true;

        string? envRootX86 = Environment.GetEnvironmentVariable("DOTNET_ROOT(x86)");
        if (HasDotNet10DesktopInDirectory(envRootX86, out foundVersion))
            return true;

        string pfRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
        if (HasDotNet10DesktopInDirectory(pfRoot, out foundVersion))
            return true;

        string localDotNet = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "dotnet");
        if (HasDotNet10DesktopInDirectory(localDotNet, out foundVersion))
            return true;

        string userDotNet = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet");
        if (HasDotNet10DesktopInDirectory(userDotNet, out foundVersion))
            return true;

        foreach (string regPath in new[]
        {
            @"SOFTWARE\WOW6432Node\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App",
            @"SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App"
        })
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(regPath);
                if (key is null) continue;
                Version? best = null;
                string? bestName = null;
                foreach (var name in key.GetValueNames())
                {
                    if (!TryParseVersion(name, out var ver) || ver.Major != 10)
                        continue;
                    if (key.GetValue(name) is int flag && flag == 0)
                        continue;
                    if (best is null || ver > best)
                    {
                        best = ver;
                        bestName = name;
                    }
                }
                if (bestName is not null)
                {
                    foundVersion = bestName;
                    return true;
                }
            }
            catch { }
        }

        return false;
    }

    internal static string? FindWingetPath()
    {
        try
        {
            string localApp = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", "winget.exe");
            if (File.Exists(localApp))
                return localApp;

            string pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string candidate = Path.Combine(dir, "winget.exe");
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        catch { }

        return null;
    }

    internal static int CompareThreePartVersion(Version a, Version b)
    {
        int cmp = a.Major.CompareTo(b.Major);
        if (cmp != 0) return cmp;
        cmp = a.Minor.CompareTo(b.Minor);
        if (cmp != 0) return cmp;
        return Math.Max(0, a.Build).CompareTo(Math.Max(0, b.Build));
    }

    internal static AppBuildFlavor ResolveEffectiveFlavorForUpdate(
        AppBuildFlavor detectedFlavor,
        bool hasDotNet10Desktop,
        string? processPath,
        string? explicitPreferredFlavor)
    {
        if (detectedFlavor == AppBuildFlavor.Lite)
            return AppBuildFlavor.Lite;

        if (hasDotNet10Desktop
            && !string.Equals(explicitPreferredFlavor, "Standalone", StringComparison.OrdinalIgnoreCase))
        {
            string? fileName = string.IsNullOrWhiteSpace(processPath) ? null : Path.GetFileName(processPath);
            if ((!string.IsNullOrWhiteSpace(fileName)
                 && fileName.StartsWith("MagicTray-lite", StringComparison.OrdinalIgnoreCase))
                || string.Equals(explicitPreferredFlavor, "Lite", StringComparison.OrdinalIgnoreCase))
            {
                return AppBuildFlavor.Lite;
            }
        }

        return detectedFlavor;
    }

    internal static ApplicationUpdate? SelectUpdateForCurrentFlavor(
        AppBuildFlavor currentFlavor,
        bool hasDotNet10Desktop,
        ApplicationUpdate? standaloneRelease,
        ApplicationUpdate? liteRelease)
    {
        if (currentFlavor == AppBuildFlavor.Lite && hasDotNet10Desktop)
            return liteRelease;
        return standaloneRelease ?? (hasDotNet10Desktop ? liteRelease : null);
    }

    internal async Task<ApplicationUpdate?> FetchLatestReleaseForFlavorAsync(
        AppBuildFlavor targetFlavor,
        CancellationToken cancellationToken = default)
    {
        var check = await CheckAsync(cancellationToken);
        if (check is null)
            return null;
        return targetFlavor == AppBuildFlavor.Lite ? check.LiteRelease : check.StandaloneRelease;
    }

    internal static bool TryExtractTagFromReleaseUrl(Uri? location, out string tag)
    {
        tag = string.Empty;
        if (location is null)
            return false;

        string path = location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString;
        int q = path.IndexOfAny(['?', '#']);
        if (q >= 0)
            path = path[..q];
        path = path.TrimEnd('/');

        const string marker = "/releases/tag/";
        int idx = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
            return false;

        string candidate = path[(idx + marker.Length)..].Trim('/');
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Contains('/'))
            return false;

        tag = candidate;
        return true;
    }

    internal const long HardMaxUpdateDownloadBytes = 250L * 1024 * 1024;
    private static readonly TimeSpan ElevatedReplaceTimeout = TimeSpan.FromSeconds(45);

    internal static bool IsEligibleStableRelease(JsonElement root)
    {
        if (root.TryGetProperty("draft", out var draftEl) && draftEl.ValueKind == JsonValueKind.True)
            return false;
        if (root.TryGetProperty("prerelease", out var preEl) && preEl.ValueKind == JsonValueKind.True)
            return false;
        return true;
    }

    internal static string? TryParseSha256FromSums(string? sumsText, string assetName = "MagicTray.exe")
    {
        if (string.IsNullOrWhiteSpace(sumsText) || string.IsNullOrWhiteSpace(assetName))
            return null;

        string? matched = null;
        foreach (var rawLine in sumsText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length < 66)
                continue;

            string hex = line[..64];
            if (!hex.All(Uri.IsHexDigit))
                continue;

            if (!char.IsWhiteSpace(line[64]))
                continue;

            string file = line[64..].TrimStart().TrimStart('*');
            if (string.Equals(file, assetName, StringComparison.OrdinalIgnoreCase))
            {
                if (matched is not null && !string.Equals(matched, hex, StringComparison.OrdinalIgnoreCase))
                    return null;
                matched = hex;
            }
        }

        return matched;
    }

    /// <summary>
    /// Проверяет последний релиз. При 403/429 от REST API (rate limit) или сетевой ошибке
    /// переключается на запасную проверку через веб-редирект releases/latest + SHA256SUMS.txt.
    /// </summary>
    internal async Task<ApplicationUpdateCheck?> CheckAsync(CancellationToken cancellationToken = default)
    {
        using var checkCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        checkCancellation.CancelAfter(TimeSpan.FromSeconds(30));

        try
        {
            using var response = await SendWithProxyFallbackAsync(
                LatestReleaseApi,
                (client, token) => client.GetAsync(LatestReleaseApi, token),
                Http,
                DirectHttp,
                cancellationToken,
                perAttemptTimeout: TimeSpan.FromSeconds(15));
            if (response.IsSuccessStatusCode)
            {
                await using var stream = await response.Content.ReadAsStreamAsync(checkCancellation.Token);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: checkCancellation.Token);
                var root = document.RootElement;
                if (!IsEligibleStableRelease(root))
                    return new ApplicationUpdateCheck(null, null);

                var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
                if (!TryParseVersion(tag, out var latestVersion))
                    return new ApplicationUpdateCheck(null, null);

                if (!root.TryGetProperty("assets", out var assets))
                    return new ApplicationUpdateCheck(latestVersion, null);

                var pageText = root.TryGetProperty("html_url", out var page) ? page.GetString() : null;
                var releasePage = Uri.TryCreate(pageText, UriKind.Absolute, out var pageUrl) && IsTrustedReleaseUri(pageUrl)
                    ? pageUrl
                    : new Uri("https://github.com/Beskrov/MagicTray/releases/latest");

                Uri? sumsUrl = null;
                ApplicationUpdate? standaloneRelease = null;
                ApplicationUpdate? liteRelease = null;

                foreach (var asset in assets.EnumerateArray())
                {
                    if (!asset.TryGetProperty("name", out var nameEl)
                        || !asset.TryGetProperty("browser_download_url", out var downloadText)
                        || !Uri.TryCreate(downloadText.GetString(), UriKind.Absolute, out var assetUrl)
                        || !IsTrustedReleaseUri(assetUrl))
                        continue;

                    string assetName = nameEl.GetString() ?? string.Empty;
                    if (string.Equals(assetName, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        sumsUrl = assetUrl;
                        continue;
                    }

                    bool isStandalone = string.Equals(assetName, StandaloneAssetName, StringComparison.OrdinalIgnoreCase);
                    bool isLite = string.Equals(assetName, LiteAssetName, StringComparison.OrdinalIgnoreCase);
                    if (!isStandalone && !isLite)
                        continue;

                    var size = asset.TryGetProperty("size", out var sizeElement) && sizeElement.TryGetInt64(out var value)
                        ? value
                        : 0;
                    var digest = asset.TryGetProperty("digest", out var digestElement)
                        ? digestElement.GetString()
                        : null;
                    var sha256 = digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true
                        ? digest[7..]
                        : null;

                    var candidate = new ApplicationUpdate(
                        latestVersion,
                        assetUrl,
                        releasePage,
                        size,
                        sha256,
                        isLite ? AppBuildFlavor.Lite : AppBuildFlavor.Standalone,
                        isLite ? LiteAssetName : StandaloneAssetName);

                    if (isLite)
                        liteRelease = candidate;
                    else
                        standaloneRelease = candidate;
                }

                bool needSums = sumsUrl is not null
                    && ((standaloneRelease is not null && !IsValidSha256Hex(standaloneRelease.Sha256))
                        || (liteRelease is not null && !IsValidSha256Hex(liteRelease.Sha256)));
                if (needSums && sumsUrl is not null)
                {
                    try
                    {
                        string sumsText = await SendWithProxyFallbackAsync(
                            sumsUrl,
                            (client, token) => client.GetStringAsync(sumsUrl, token),
                            Http,
                            DirectHttp,
                            cancellationToken,
                            perAttemptTimeout: TimeSpan.FromSeconds(15));
                        if (standaloneRelease is not null && !IsValidSha256Hex(standaloneRelease.Sha256))
                            standaloneRelease = standaloneRelease with { Sha256 = TryParseSha256FromSums(sumsText, StandaloneAssetName) };
                        if (liteRelease is not null && !IsValidSha256Hex(liteRelease.Sha256))
                            liteRelease = liteRelease with { Sha256 = TryParseSha256FromSums(sumsText, LiteAssetName) };
                    }
                    catch (Exception ex)
                    {
                        AppLog.Info($"Could not fetch SHA256SUMS.txt from release API asset: {ex.Message}");
                    }
                }

                ApplicationUpdate? activeUpdate = null;
                if (CompareThreePartVersion(latestVersion, CurrentVersion) > 0)
                {
                    var detectedFlavor = CurrentBuildFlavor;
                    bool hasDotNet10 = detectedFlavor == AppBuildFlavor.Lite || IsDotNet10DesktopRuntimeInstalled(out _);
                    var effectiveFlavor = ResolveEffectiveFlavorForUpdate(
                        detectedFlavor, hasDotNet10, Environment.ProcessPath, HardwareSettings.PreferredBuildFlavor);
                    activeUpdate = SelectUpdateForCurrentFlavor(
                        effectiveFlavor,
                        hasDotNet10,
                        standaloneRelease,
                        liteRelease);
                }

                return new ApplicationUpdateCheck(latestVersion, activeUpdate, standaloneRelease, liteRelease);
            }

            AppLog.Info($"Application update check got no answer: {(int)response.StatusCode} ({response.ReasonPhrase}); falling back to GitHub releases/latest redirect");
        }
        catch (HttpRequestException ex)
        {
            AppLog.Info($"GitHub API check failed ({ex.Message}); falling back to GitHub releases/latest redirect");
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            AppLog.Info($"GitHub API check timed out ({ex.Message}); falling back to GitHub releases/latest redirect");
        }

        return await CheckViaWebRedirectAsync(cancellationToken);
    }

    private async Task<ApplicationUpdateCheck?> CheckViaWebRedirectAsync(CancellationToken cancellationToken)
    {
        try
        {
            Uri? location = null;
            using (var headResp = await SendWithProxyFallbackAsync(
                LatestReleaseWebUrl,
                async (client, token) =>
                {
                    using var headReq = new HttpRequestMessage(HttpMethod.Head, LatestReleaseWebUrl);
                    return await client.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead, token);
                },
                RedirectProbeHttp,
                DirectRedirectProbeHttp,
                cancellationToken,
                perAttemptTimeout: TimeSpan.FromSeconds(15)))
            {
                if ((int)headResp.StatusCode is >= 300 and < 400)
                    location = headResp.Headers.Location;
            }

            if (location is null)
            {
                using var getResp = await SendWithProxyFallbackAsync(
                    LatestReleaseWebUrl,
                    async (client, token) =>
                    {
                        using var getReq = new HttpRequestMessage(HttpMethod.Get, LatestReleaseWebUrl);
                        return await client.SendAsync(getReq, HttpCompletionOption.ResponseHeadersRead, token);
                    },
                    RedirectProbeHttp,
                    DirectRedirectProbeHttp,
                    cancellationToken,
                    perAttemptTimeout: TimeSpan.FromSeconds(15));
                if ((int)getResp.StatusCode is >= 300 and < 400)
                    location = getResp.Headers.Location;
            }

            if (!TryExtractTagFromReleaseUrl(location, out var tag)
                || !TryParseVersion(tag, out var latestVersion))
            {
                return null;
            }

            string encodedTag = Uri.EscapeDataString(tag);
            var releasePage = new Uri($"https://github.com/Beskrov/MagicTray/releases/tag/{encodedTag}");
            var standaloneUrl = new Uri($"https://github.com/Beskrov/MagicTray/releases/download/{encodedTag}/{StandaloneAssetName}");
            var liteUrl = new Uri($"https://github.com/Beskrov/MagicTray/releases/download/{encodedTag}/{LiteAssetName}");
            var sumsUrl = new Uri($"https://github.com/Beskrov/MagicTray/releases/download/{encodedTag}/SHA256SUMS.txt");

            string? standaloneSha256 = null;
            string? liteSha256 = null;
            try
            {
                string sumsText = await SendWithProxyFallbackAsync(
                    sumsUrl,
                    (client, token) => client.GetStringAsync(sumsUrl, token),
                    Http,
                    DirectHttp,
                    cancellationToken,
                    perAttemptTimeout: TimeSpan.FromSeconds(15));
                standaloneSha256 = TryParseSha256FromSums(sumsText, StandaloneAssetName);
                liteSha256 = TryParseSha256FromSums(sumsText, LiteAssetName);
            }
            catch (Exception ex)
            {
                AppLog.Info($"Could not fetch SHA256SUMS.txt via redirect fallback: {ex.Message}");
            }

            var standaloneRelease = new ApplicationUpdate(
                latestVersion, standaloneUrl, releasePage, 0, standaloneSha256,
                AppBuildFlavor.Standalone, StandaloneAssetName);
            var liteRelease = new ApplicationUpdate(
                latestVersion, liteUrl, releasePage, 0, liteSha256,
                AppBuildFlavor.Lite, LiteAssetName);

            ApplicationUpdate? activeUpdate = null;
            if (CompareThreePartVersion(latestVersion, CurrentVersion) > 0)
            {
                var detectedFlavor = CurrentBuildFlavor;
                bool hasDotNet10 = detectedFlavor == AppBuildFlavor.Lite || IsDotNet10DesktopRuntimeInstalled(out _);
                var effectiveFlavor = ResolveEffectiveFlavorForUpdate(
                    detectedFlavor, hasDotNet10, Environment.ProcessPath, HardwareSettings.PreferredBuildFlavor);
                activeUpdate = SelectUpdateForCurrentFlavor(
                    effectiveFlavor,
                    hasDotNet10,
                    standaloneRelease,
                    liteRelease);
            }

            return new ApplicationUpdateCheck(latestVersion, activeUpdate, standaloneRelease, liteRelease);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLog.Info($"GitHub web redirect fallback failed: {ex.Message}");
            return null;
        }
    }

    internal async Task DownloadAndRestartAsync(
        ApplicationUpdate update,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsTrustedReleaseUri(update.DownloadUrl))
            throw new InvalidDataException(L.T(
                "Ссылка загрузки обновления указывает на недоверенный адрес.",
                "Update download URL points to an untrusted host.",
                "更新下载地址指向不受信任的主机。"));

        var updateDirectory = Path.Combine(UpdateRoot, update.Version.ToString());
        Directory.CreateDirectory(updateDirectory);
        string safeAssetName = string.IsNullOrWhiteSpace(update.AssetName) ? StandaloneAssetName : Path.GetFileName(update.AssetName);
        var downloadedPath = Path.Combine(updateDirectory, safeAssetName);

        using (var response = await SendWithProxyFallbackAsync(
                   update.DownloadUrl,
                   (client, token) => client.GetAsync(update.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token),
                   Http,
                   DirectHttp,
                   cancellationToken))
        {
            response.EnsureSuccessStatusCode();
            if (response.RequestMessage?.RequestUri is { } finalUri && !IsTrustedReleaseUri(finalUri))
                throw new InvalidDataException(L.T(
                    "Переадресация загрузки обновления ведёт на недоверенный адрес.",
                    "Update download redirected to an untrusted host.",
                    "更新下载被重定向至不受信任的主机。"));
            var total = response.Content.Headers.ContentLength ?? update.Size;
            long maxAllowedBytes = update.Size > 0
                ? Math.Min(update.Size, HardMaxUpdateDownloadBytes)
                : HardMaxUpdateDownloadBytes;
            if (response.Content.Headers.ContentLength is { } contentLength
                && (contentLength > maxAllowedBytes || (update.Size > 0 && contentLength != update.Size)))
                throw new InvalidDataException(L.T(
                    "Размер файла обновления не соответствует заявленному в релизе.",
                    "Update response size does not match the release asset.",
                    "更新响应大小与发布文件不匹配。"));

            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var destination = new FileStream(
                downloadedPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
            var buffer = new byte[81920];
            long written = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                if (written + read > maxAllowedBytes)
                    throw new InvalidDataException(L.T(
                        "Загрузка прервана: файл обновления превысил ожидаемый размер.",
                        "Download aborted: update file exceeded the expected size.",
                        "下载已中止：更新文件超出预期大小。"));

                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                written += read;
                if (total > 0)
                    progress?.Report((int)Math.Clamp(written * 100 / total, 0, 100));
            }
        }

        string verifiedSha256 = await ValidateDownloadedApplicationAsync(downloadedPath, update, cancellationToken);
        PreloadReferencedAssemblies();
        await ApplyUpdateAsync(downloadedPath, verifiedSha256, cancellationToken);
        StartUpdatedApplication();
        Application.Exit();
    }

    internal static async Task<string> ValidateDownloadedApplicationAsync(
        string path,
        ApplicationUpdate update,
        CancellationToken cancellationToken)
    {
        if (update.Size > 0 && new FileInfo(path).Length != update.Size)
            throw new InvalidDataException(L.T(
                "Размер загруженного обновления не совпадает с размером файла релиза.",
                "The downloaded update size does not match the release asset.",
                "下载的更新大小与发布文件不匹配。"));

        using (var stream = File.OpenRead(path))
        {
            if (stream.Length < 1024 * 1024 || stream.ReadByte() != 'M' || stream.ReadByte() != 'Z')
                throw new InvalidDataException(L.T(
                    "Загруженный файл обновления повреждён.",
                    "The downloaded update file is invalid.",
                    "下载的更新文件无效。"));
        }

        if (!IsValidSha256Hex(update.Sha256))
            throw new InvalidDataException(L.T(
                "Не удалось получить контрольную сумму SHA-256 обновления. Установка прервана из соображений безопасности — скачайте релиз вручную со страницы GitHub.",
                "Could not obtain the SHA-256 checksum for this update. Installation was aborted for safety — please download the release manually from GitHub.",
                "无法获取此更新的 SHA-256 校验和。出于安全考虑已中止安装，请从 GitHub 发布页手动下载。"));

        string actualHash;
        await using (var stream = File.OpenRead(path))
            actualHash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));

        if (!actualHash.Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(L.T(
                "Контрольная сумма обновления приложения не совпадает.",
                "The application update checksum does not match.",
                "应用程序更新校验和不匹配。"));

        var fileVersionText = FileVersionInfo.GetVersionInfo(path).FileVersion;
        if (!TryParseVersion(fileVersionText, out var fileVersion)
            || fileVersion.Major != update.Version.Major
            || fileVersion.Minor != update.Version.Minor
            || fileVersion.Build != update.Version.Build)
            throw new InvalidDataException(L.T(
                "Версия загруженного приложения не совпадает с версией релиза.",
                "The downloaded application version does not match the release.",
                "下载的应用程序版本与发布版本不匹配。"));

        return actualHash;
    }

    /// <summary>
    /// Загружает все сборки, от которых зависит приложение. Single-file exe
    /// подгружает их из своего файла лениво, по пути запуска; после замены
    /// exe по этому пути уже другой файл, и первая же новая сборка - например,
    /// System.Diagnostics.Process для перезапуска - не загрузится.
    /// </summary>
    internal static void PreloadReferencedAssembliesIfOnRemovableDrive()
    {
        if (!AppPaths.IsPortable)
            return;
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
                return;
            string? root = Path.GetPathRoot(exe);
            if (string.IsNullOrWhiteSpace(root))
                return;
            if (new DriveInfo(root).DriveType != DriveType.Removable)
                return;
            PreloadReferencedAssemblies();
        }
        catch { }
    }

    internal static void PreloadReferencedAssemblies()
    {
        var loaded = new HashSet<string>(
            AppDomain.CurrentDomain.GetAssemblies().Select(assembly => assembly.GetName().Name ?? string.Empty),
            StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<Assembly>(AppDomain.CurrentDomain.GetAssemblies());
        while (pending.TryPop(out var assembly))
        {
            foreach (var reference in assembly.GetReferencedAssemblies())
            {
                if (reference.Name is null || !loaded.Add(reference.Name))
                    continue;
                try
                {
                    pending.Push(Assembly.Load(reference));
                }
                catch (Exception exception) when (exception is IOException or BadImageFormatException)
                {
                    // Сборки, которых нет в поставке, приложению и не нужны.
                }
            }
        }
    }

    /// <summary>
    /// Ставит новую сборку на место текущей. Переименовать работающий exe
    /// Windows разрешает, поэтому замена идёт прямо из этого процесса: ни
    /// вспомогательного скрипта, ни ожидания выхода приложения не нужно.
    /// Права администратора запрашиваются только там, где каталог приложения
    /// закрыт на запись, - например, если portable-файл лежит в Program Files.
    /// </summary>
    private async Task ApplyUpdateAsync(string downloadedPath, string expectedSha256, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var targetPath = ResolveTargetPath();
        var backupPath = ChooseBackupPath(targetPath);

        if (!TryReplaceInPlace(downloadedPath, targetPath, backupPath))
            await ReplaceElevatedAsync(downloadedPath, targetPath, backupPath, expectedSha256, cancellationToken);

        HideBackup(backupPath);
        TryDeleteDirectory(Path.GetDirectoryName(downloadedPath));
    }

    /// <summary>
    /// Имя для прежней сборки. Обычно достаточно версии, но если файл прошлого
    /// обновления ещё занят, берём уникальное имя - иначе переименование
    /// сорвётся и приложение зря попросит права администратора.
    /// </summary>
    private string ChooseBackupPath(string targetPath)
    {
        var backupPath = $"{targetPath}.{CurrentVersion.ToString(3)}{BackupSuffix}";
        TryDeleteFile(backupPath);
        return File.Exists(backupPath)
            ? $"{targetPath}.{CurrentVersion.ToString(3)}-{Environment.TickCount64:x}{BackupSuffix}"
            : backupPath;
    }

    private static string ResolveTargetPath()
    {
        var targetPath = Environment.ProcessPath
            ?? throw new InvalidOperationException(L.T(
                "Не удалось определить путь к приложению.",
                "The application path is unavailable.",
                "无法确定应用程序路径。"));
        if (!string.Equals(Path.GetExtension(targetPath), ".exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(L.T(
                "Автообновление доступно только для собранного exe-файла.",
                "Automatic update is available only for the packaged exe.",
                "自动更新仅适用于打包后的 exe 文件。"));
        return targetPath;
    }

    /// <summary>
    /// Возвращает false, если каталог приложения защищён и замена возможна
    /// только с повышением прав. При сбое копирования прежняя сборка
    /// возвращается на место, иначе приложение исчезло бы из своего каталога.
    /// </summary>
    private static bool TryReplaceInPlace(string downloadedPath, string targetPath, string backupPath)
    {
        try
        {
            File.Move(targetPath, backupPath);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            AppLog.Info($"In-place application update is unavailable: {exception.Message}");
            return false;
        }

        try
        {
            File.Move(downloadedPath, targetPath);
            return true;
        }
        catch
        {
            TryRestore(backupPath, targetPath);
            throw;
        }
    }

    internal static bool ReplaceBinaryCore(
        string sourcePath,
        string targetPath,
        string backupPath,
        string? expectedSha256,
        string? expectedTargetPath = null)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)
            || string.IsNullOrWhiteSpace(targetPath)
            || string.IsNullOrWhiteSpace(backupPath)
            || !IsValidSha256Hex(expectedSha256))
            return false;

        if (!string.Equals(Path.GetExtension(sourcePath), ".exe", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetExtension(targetPath), ".exe", StringComparison.OrdinalIgnoreCase))
            return false;

        string fullSource = Path.GetFullPath(sourcePath);
        string fullTarget = Path.GetFullPath(targetPath);
        string fullBackup = Path.GetFullPath(backupPath);

        if (!string.IsNullOrWhiteSpace(expectedTargetPath)
            && !string.Equals(fullTarget, Path.GetFullPath(expectedTargetPath), StringComparison.OrdinalIgnoreCase))
        {
            AppLog.Error("Elevated replace aborted: target path does not match current application executable.");
            return false;
        }

        string? targetDir = Path.GetDirectoryName(fullTarget);
        string? backupDir = Path.GetDirectoryName(fullBackup);
        if (string.IsNullOrWhiteSpace(targetDir)
            || !string.Equals(targetDir, backupDir, StringComparison.OrdinalIgnoreCase)
            || !fullBackup.EndsWith(BackupSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string localAppDir = Path.GetFullPath(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MagicTray"));
        string dataDir = Path.GetFullPath(AppPaths.DataDir);
        string tempDir = Path.GetFullPath(Path.GetTempPath());
        bool inSafeStagingDir = IsPathUnderDirectory(fullSource, localAppDir)
            || IsPathUnderDirectory(fullSource, dataDir)
            || IsPathUnderDirectory(fullSource, tempDir);
        if (!inSafeStagingDir || !File.Exists(fullSource) || !File.Exists(fullTarget))
            return false;

        // Повторно проверяем SHA-256 прямо перед заменой (защита от подмены TOCTOU между загрузкой и UAC).
        string actualSha256;
        using (var sourceStream = File.OpenRead(fullSource))
            actualSha256 = Convert.ToHexString(SHA256.HashData(sourceStream));
        if (!actualSha256.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            AppLog.Error("Elevated replace aborted: source binary SHA-256 mismatch.");
            return false;
        }

        if (File.Exists(fullBackup))
            File.Delete(fullBackup);

        File.Move(fullTarget, fullBackup);
        try
        {
            File.Copy(fullSource, fullTarget, overwrite: true);
            return true;
        }
        catch
        {
            TryRestore(fullBackup, fullTarget);
            throw;
        }
    }

    private static bool IsPathUnderDirectory(string candidatePath, string directoryPath)
    {
        string normalizedDir = directoryPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        return candidatePath.StartsWith(normalizedDir, StringComparison.OrdinalIgnoreCase);
    }

    internal static int RunReplaceCli(string? sourcePath, string? targetPath, string? backupPath, string? expectedSha256)
    {
        try
        {
            if (sourcePath is null || targetPath is null || backupPath is null || !IsValidSha256Hex(expectedSha256))
                return 2;
            string? expectedTarget = Environment.ProcessPath;
            return ReplaceBinaryCore(sourcePath, targetPath, backupPath, expectedSha256, expectedTarget) ? 0 : 2;
        }
        catch (Exception exception)
        {
            AppLog.Error("Elevated application replace failed", exception);
            return 1;
        }
    }

    private static async Task ReplaceElevatedAsync(
        string downloadedPath,
        string targetPath,
        string backupPath,
        string expectedSha256,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo(ResolveTargetPath())
        {
            Arguments = AppPaths.AppendPortableArg($"--replace-app \"{downloadedPath}\" \"{targetPath}\" \"{backupPath}\" \"{expectedSha256}\""),
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };

        Process? started;
        try
        {
            started = Process.Start(startInfo);
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            // Пользователь закрыл запрос UAC - это отказ, а не ошибка.
            throw new OperationCanceledException(cancellationToken);
        }

        using var process = started
            ?? throw new InvalidOperationException(L.T(
                "Не удалось запустить обновление приложения.",
                "Could not start the application updater.",
                "无法启动应用程序更新程序。"));
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(ElevatedReplaceTimeout);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException(L.T(
                "Превышено время ожидания замены файла приложения.",
                "Timed out waiting for the application file replacement.",
                "等待替换应用程序文件超时。"));
        }
        if (process.ExitCode != 0)
            throw new IOException(L.T(
                "Не удалось заменить файл приложения.",
                "Could not replace the application file.",
                "无法替换应用程序文件。"));
    }

    /// <summary>
    /// Запускает обновлённую сборку. Прежний процесс ещё держит mutex
    /// единственного экземпляра, поэтому новая получает его pid и дожидается
    /// выхода. Запуск идёт из текущего процесса, так что новая копия
    /// наследует обычные права пользователя, а не права установщика.
    /// </summary>
    private static void StartUpdatedApplication()
    {
        var targetPath = ResolveTargetPath();
        var startInfo = new ProcessStartInfo(targetPath)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(targetPath) ?? string.Empty
        };
        startInfo.ArgumentList.Add(RestartArgument);
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add(Program.JustUpdatedArg);
        if (AppPaths.IsPortable)
            startInfo.ArgumentList.Add(AppPaths.PortableArg);
        _ = Process.Start(startInfo)
            ?? throw new InvalidOperationException(L.T(
                "Не удалось перезапустить приложение.",
                "Could not restart the application.",
                "无法重新启动应用程序。"));
    }

    /// <summary>Убирает следы прошлого обновления: прежний exe и скачанные файлы.</summary>
    internal static void RemoveUpdateLeftovers()
    {
        try
        {
            var targetPath = Environment.ProcessPath;
            var directory = targetPath is null ? null : Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                foreach (var leftover in Directory.EnumerateFiles(
                             directory, $"{Path.GetFileName(targetPath)}.*{BackupSuffix}"))
                    TryDeleteFile(leftover);
            TryDeleteDirectory(UpdateRoot);
        }
        catch (Exception exception)
        {
            AppLog.Error("Application update cleanup failed", exception);
        }
    }

    private static void HideBackup(string path)
    {
        try
        {
            if (File.Exists(path))
                File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryRestore(string backupPath, string targetPath)
    {
        try
        {
            if (File.Exists(backupPath) && !File.Exists(targetPath))
                File.Move(backupPath, targetPath);
        }
        catch (Exception exception)
        {
            AppLog.Error("Rolling back the application update failed", exception);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return;
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string? path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                Directory.Delete(path, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool TryParseVersion(string? text, out Version version)
    {
        var value = (text ?? string.Empty).Trim().TrimStart('v', 'V');
        var suffix = value.IndexOfAny(['-', '+', ' ']);
        if (suffix >= 0)
            value = value[..suffix];
        return Version.TryParse(value, out version!);
    }

    private static HttpClient CreateHttpClient(bool useProxy)
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = useProxy,
            ConnectTimeout = TimeSpan.FromSeconds(10)
        })
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MagicTray/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private static HttpClient CreateRedirectProbeHttpClient(bool useProxy)
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = useProxy,
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(10)
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("MagicTray/1.0");
        return client;
    }
}
