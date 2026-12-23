// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using RemoteBuddy.Core.Diagnostics;

namespace RemoteBuddy.App.Services;

internal sealed record WindowsRelease(
    string Tag,
    long PackageSize,
    Version Version,
    bool FromGitHub = false,
    string? DownloadUrl = null,
    string? Sha256 = null,
    string? BackupDownloadUrl = null,
    bool HasDigestConflict = false)
{
    internal const string DownloadsBaseUrl = "https://remote.zfdang.com/downloads";
    internal const string DownloadsUrl = DownloadsBaseUrl + "/#platform-windows";
    private const string ManifestUrl = DownloadsBaseUrl + "/windows-latest.json";
    private const string GitHubReleaseUrl = "https://api.github.com/repos/zfdang/remote-buddy-windows/releases/latest";
    private const int MaxManifestBytes = 64 * 1024;
    private const long MaxDownloadBytes = 512L * 1024 * 1024;
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(8)
    };
    private static readonly HttpClient DownloadClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    internal bool CanInstall => DownloadCandidates.Count > 0 && IsSha256Hex(Sha256);

    /// <summary>
    /// Ordered, deduplicated download sources: the official website first, GitHub as backup.
    /// Every candidate is verified against the same SHA-256 and package size.
    /// </summary>
    internal IReadOnlyList<string> DownloadCandidates
    {
        get
        {
            var urls = new List<string>(2);
            foreach (string? candidate in new[] { DownloadUrl, BackupDownloadUrl })
            {
                if (candidate is null || !Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ||
                    !IsTrustedDownloadUri(uri))
                    continue;
                if (!urls.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                    urls.Add(candidate);
            }
            return urls;
        }
    }

    internal static bool IsTrustedUpdateUri(Uri? uri)
    {
        if (uri is not { IsAbsoluteUri: true, IsDefaultPort: true } ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        string host = uri.Host;
        return string.Equals(host, "remote.zfdang.com", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "api.github.com", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "github.com", StringComparison.OrdinalIgnoreCase);
    }

    // Release asset downloads redirect from github.com to GitHub's asset CDN.
    internal static bool IsTrustedDownloadUri(Uri? uri)
    {
        if (uri is not { IsAbsoluteUri: true, IsDefaultPort: true } ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return false;

        return IsTrustedUpdateUri(uri)
            || string.Equals(uri.Host, "objects.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Host, "release-assets.githubusercontent.com", StringComparison.OrdinalIgnoreCase)
            || string.Equals(uri.Host, "github-releases.githubusercontent.com", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsSha256Hex(string? value) =>
        value is { Length: 64 } && value.All(static c => char.IsAsciiHexDigit(c));

    internal static string? NormalizeSha256(string? value)
    {
        if (value is null) return null;
        string trimmed = value.Trim();
        if (trimmed.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed["sha256:".Length..];
        return IsSha256Hex(trimmed) ? trimmed.ToLowerInvariant() : null;
    }

    public string DownloadPage => FromGitHub
        ? $"https://github.com/zfdang/remote-buddy-windows/releases/tag/{Tag}"
        : DownloadsUrl;

    public string PackageDescription => $"Windows x64 · {PackageSize / 1048576.0:0.0} MB";

    internal static string FormatTag(Version version) =>
        $"v{version.Major:D2}-{version.Minor:D2}-{version.Build:D2}.{version.Revision:D3}";

    internal static string GetGitHubPackageDownloadUrl(string tag) =>
        $"https://github.com/zfdang/remote-buddy-windows/releases/download/{tag}/Remote_Buddy_Windows_{tag}_x64.zip";

    internal static WindowsRelease? MergeOfficialWithGitHubBackup(WindowsRelease? site, WindowsRelease? github)
    {
        if (site is null) return github;
        if (site.HasDigestConflict) return site;

        if (github is not null && string.Equals(github.Tag, site.Tag, StringComparison.OrdinalIgnoreCase))
        {
            if (site.Sha256 is not null && github.Sha256 is not null &&
                !string.Equals(site.Sha256, github.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return site with { Sha256 = null, HasDigestConflict = true };
            }

            return site with
            {
                Sha256 = site.Sha256 ?? github.Sha256,
                BackupDownloadUrl = site.BackupDownloadUrl ?? github.DownloadUrl
            };
        }

        if (site.Sha256 is not null && site.BackupDownloadUrl is null)
        {
            return site with
            {
                BackupDownloadUrl = TrustedDownloadUrl(GetGitHubPackageDownloadUrl(site.Tag))
            };
        }

        return site;
    }

    internal static async Task<WindowsRelease> FetchAsync(CancellationToken cancellationToken)
    {
        var site = await FetchSourceAsync(ManifestUrl, Parse, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        WindowsRelease? github = null;
        if (site is null || (site.Sha256 is null && !site.HasDigestConflict))
        {
            github = await FetchSourceAsync(GitHubReleaseUrl, ParseGitHubRelease, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }

        return MergeOfficialWithGitHubBackup(site, github)
            ?? throw new HttpRequestException("Neither the Windows download manifest nor the official GitHub release was available.");
    }

    internal static async Task DownloadAndVerifyAsync(
        WindowsRelease release,
        string destinationPath,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        if (!release.CanInstall)
            throw new InvalidDataException("The release does not provide a verifiable download.");

        Exception? lastError = null;
        foreach (string candidate in release.DownloadCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(0);
            var uri = new Uri(candidate);
            try
            {
                await DownloadFromAsync(uri, release, destinationPath, progress, cancellationToken)
                    .ConfigureAwait(false);
                AppLogger.Info($"Downloaded update package for {release.Tag} from {uri.Host}.", "WindowsRelease");
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException &&
                ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException)
            {
                lastError = ex;
                AppLogger.Warn(
                    $"Update download from {uri.Host} failed ({ex.GetType().Name}: {ex.Message}); trying backup source.",
                    "WindowsRelease");
            }
        }

        throw lastError ?? new InvalidDataException("The release does not provide a verifiable download.");
    }

    private static async Task DownloadFromAsync(
        Uri initialUri,
        WindowsRelease release,
        string destinationPath,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));

        string partPath = destinationPath + ".part";
        try
        {
            var currentUri = initialUri;
            for (int hop = 0; hop <= 3; hop++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
                request.Headers.UserAgent.ParseAdd("RemoteBuddy-Windows/1.0");
                HttpResponseMessage response;
                try
                {
                    response = await DownloadClient.SendAsync(
                        request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                {
                    throw new HttpRequestException("Update download timed out.");
                }
                using var ownedResponse = response;

                int code = (int)response.StatusCode;
                if (code is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
                {
                    var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                    if (!IsTrustedDownloadUri(nextUri))
                        throw new HttpRequestException($"Blocked untrusted update redirect host: {nextUri.Host}");
                    currentUri = nextUri;
                    continue;
                }

                response.EnsureSuccessStatusCode();
                long? contentLength = response.Content.Headers.ContentLength;
                if (contentLength is > MaxDownloadBytes)
                    throw new InvalidDataException("Update package exceeds the maximum allowed size.");
                if (contentLength is > 0 && contentLength.Value != release.PackageSize)
                    throw new InvalidDataException("Update package size mismatch.");
                long expectedLength = contentLength is > 0 ? contentLength.Value : release.PackageSize;

                await using var source = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long total = 0;
                await using (var target = new FileStream(
                    partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    byte[] buffer = new byte[81920];
                    int read;
                    while (true)
                    {
                        try
                        {
                            read = await source.ReadAsync(buffer, deadline.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
                        {
                            throw new HttpRequestException("Update download timed out.");
                        }
                        if (read <= 0) break;

                        hash.AppendData(buffer, 0, read);
                        await target.WriteAsync(buffer.AsMemory(0, read), deadline.Token).ConfigureAwait(false);
                        total += read;
                        if (total > MaxDownloadBytes)
                            throw new InvalidDataException("Update package exceeds the maximum allowed size.");
                        if (expectedLength > 0)
                            progress?.Report(Math.Min(99.0, total * 100.0 / expectedLength));
                    }
                    await target.FlushAsync(deadline.Token).ConfigureAwait(false);
                }

                string actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                if (!string.Equals(actual, release.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Update package SHA-256 mismatch.");
                if (total != release.PackageSize)
                    throw new InvalidDataException("Update package size mismatch.");
                File.Move(partPath, destinationPath, overwrite: true);
                progress?.Report(100);
                return;
            }

            throw new HttpRequestException("Exceeded maximum update redirects.");
        }
        finally
        {
            try { if (File.Exists(partPath)) File.Delete(partPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// The official website is the authoritative update source; GitHub is used only
    /// when the website manifest is unavailable.
    /// </summary>
    internal static WindowsRelease? PreferOfficialWithGithubBackup(WindowsRelease? site, WindowsRelease? github) =>
        site ?? github;

    private static async Task<WindowsRelease?> FetchSourceAsync(
        string url, Func<JsonElement, WindowsRelease> parse, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var currentUri = new Uri(url);
            if (!IsTrustedUpdateUri(currentUri))
                throw new HttpRequestException($"Blocked untrusted update source host: {currentUri.Host}");

            HttpResponseMessage? response = null;
            try
            {
                for (int hop = 0; hop <= 3; hop++)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
                    request.Headers.UserAgent.ParseAdd("RemoteBuddy-Windows/1.0");
                    response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                        .ConfigureAwait(false);
                    int code = (int)response.StatusCode;
                    if (code is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
                    {
                        var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                        response.Dispose();
                        response = null;
                        if (!IsTrustedUpdateUri(nextUri))
                            throw new HttpRequestException($"Blocked untrusted update redirect host: {nextUri.Host}");
                        currentUri = nextUri;
                        continue;
                    }
                    break;
                }

                if (response == null)
                    throw new HttpRequestException("Exceeded maximum update redirects.");

                response.EnsureSuccessStatusCode();
                await response.Content.LoadIntoBufferAsync(MaxManifestBytes, deadline.Token).ConfigureAwait(false);
                using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                using var json = await JsonDocument.ParseAsync(stream, cancellationToken: deadline.Token).ConfigureAwait(false);
                return parse(json.RootElement);
            }
            finally
            {
                response?.Dispose();
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or JsonException or
            OperationCanceledException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            AppLogger.Debug($"Windows update source unavailable: {url} ({ex.GetType().Name})", "WindowsRelease");
            return null;
        }
    }

    internal static WindowsRelease ParseGitHubRelease(JsonElement release)
    {
        string? tag = release.GetProperty("tag_name").GetString();
        Version version = RequireCanonicalTag(tag);
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())
            throw new InvalidDataException("The GitHub release is not a published stable version.");

        string name = $"Remote_Buddy_Windows_{tag}_x64.zip";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != name) continue;
            long size = asset.GetProperty("size").GetInt64();
            if (size <= 0) continue;

            string? url = TrustedDownloadUrl(ReadString(asset, "browser_download_url"));
            string? sha = NormalizeSha256(ReadString(asset, "digest"));
            return new WindowsRelease(tag!, size, version, FromGitHub: true, url, sha);
        }
        throw new InvalidDataException("The GitHub release has no matching Windows x64 package.");
    }

    internal static WindowsRelease Parse(JsonElement manifest)
    {
        string? tag = manifest.GetProperty("tag").GetString();
        Version version = RequireCanonicalTag(tag);

        var package = manifest.GetProperty("packages").GetProperty("x64");
        string? name = package.GetProperty("name").GetString();
        long size = package.GetProperty("size").GetInt64();
        if (name != $"Remote_Buddy_Windows_{tag}_x64.zip" || size <= 0)
        {
            throw new InvalidDataException("Invalid Windows x64 package metadata.");
        }

        // The website mirrors the zip at /downloads/<name>; derive that official URL
        // when the manifest does not carry an explicit url field.
        string? url = TrustedDownloadUrl(ReadString(package, "url"))
            ?? TrustedDownloadUrl($"{DownloadsBaseUrl}/{name}");
        string? sha256 = NormalizeSha256(ReadString(package, "sha256"));
        string? digest = NormalizeSha256(ReadString(package, "digest"));
        // The website manifest publishes "digest"; accept "sha256" as well for
        // forward/backward compatibility, and refuse conflicting values.
        bool hasConflict = sha256 is not null && digest is not null && sha256 != digest;
        string? sha = hasConflict ? null : (sha256 ?? digest);
        return new WindowsRelease(tag!, size, version, FromGitHub: false, url, sha, HasDigestConflict: hasConflict);
    }

    private static string? TrustedDownloadUrl(string? url) =>
        url is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsTrustedDownloadUri(uri)
            ? url
            : null;

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static Version RequireCanonicalTag(string? tag)
    {
        if (tag is not { Length: 13 } || ParseVersion(tag) is not { } version ||
            !string.Equals(FormatTag(version), tag, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid Windows release tag.");
        return version;
    }

    internal static Version? ParseVersion(string value)
    {
        string normalized = value.TrimStart('v', 'V').Replace('-', '.');
        if (!Version.TryParse(normalized, out var version) ||
            version.Revision < 0 ||
            version.Major > 99 ||
            !DateOnly.TryParseExact(
                $"{2000 + version.Major:D4}-{version.Minor:D2}-{version.Build:D2}",
                "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            return null;
        }

        // The public Windows release tag uses the last three digits of the build commit count.
        return new Version(version.Major, version.Minor, version.Build, version.Revision % 1000);
    }
}
