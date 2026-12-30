// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using RemoteBuddy.Core.Diagnostics;

namespace RemoteBuddy.App.Services;

internal sealed record WindowsReleaseNoteEntry(
    string Tag,
    Version Version,
    DateTimeOffset? PublishedAt,
    string Notes);

internal sealed record WindowsReleaseNoteSection(
    string Tag,
    DateTimeOffset? PublishedAt,
    string Notes);

internal sealed record WindowsRelease(
    string Tag,
    long PackageSize,
    Version Version,
    bool FromGitHub = false,
    string? DownloadUrl = null,
    string? Sha256 = null,
    string? BackupDownloadUrl = null,
    bool HasDigestConflict = false,
    DateTimeOffset? PublishedAt = null,
    string? ReleaseNotes = null,
    IReadOnlyList<WindowsReleaseNoteEntry>? RecentReleases = null,
    string? ReleasesUrl = null,
    WindowsUpdateSignature? Signature = null,
    string? SignatureUrl = null,
    IReadOnlyDictionary<string, string>? TrustedPublicKeys = null,
    string PackageArch = "x64")
{
    internal const string DownloadsBaseUrl = "https://remote.zfdang.com/downloads";
    internal const string DownloadsUrl = DownloadsBaseUrl + "/#platform-windows";
    private const string ManifestUrl = DownloadsBaseUrl + "/windows-latest.json";
    private const string GitHubReleaseUrl = "https://api.github.com/repos/zfdang/remote-buddy-windows/releases/latest";
    private const int MaxManifestBytes = 64 * 1024;
    private const long MaxDownloadBytes = 512L * 1024 * 1024;
    private const int MaxRecentReleases = 10;
    private const int MaxReleaseNotesChars = 4000;

    internal static string CurrentPackageArch =>
        RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";

    internal static string NormalizePackageArch(string? arch)
    {
        if (string.IsNullOrWhiteSpace(arch))
            return "x64";

        string normalized = arch.Trim().ToLowerInvariant();
        return normalized is "x64" or "arm64"
            ? normalized
            : throw new InvalidDataException($"Unsupported Windows package architecture: {arch}");
    }

    internal static string GetPackageFileName(string tag, string packageArch = "x64") =>
        $"Remote_Buddy_Windows_{tag}_{NormalizePackageArch(packageArch)}.zip";

    internal static string GetSignatureFileName(string tag, string packageArch = "x64") =>
        $"Remote_Buddy_Windows_{tag}_{NormalizePackageArch(packageArch)}.sig.json";
    private static readonly Regex StandaloneCompareLinkRegex = new(
        @"^\[查看完整变化\]\(https?://[^)\s]+\)$",
        RegexOptions.Compiled);
    private static readonly Regex GitHubPrSuffixRegex = new(
        @" by @[^\s]+ in https://github\.com/[^/\s]+/[^/\s]+/pull/(\d+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex MarkdownLinkRegex = new(
        @"\[([^\]]+)\]\(https?://[^)\s]+\)",
        RegexOptions.Compiled);
    private static readonly Regex MarkdownEscapeRegex = new(
        @"\\([\\`\*_\[\]<>])",
        RegexOptions.Compiled);
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(8)
    };
    private static readonly HttpClient DownloadClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    internal bool HasVerifiedSignature =>
        Signature is not null &&
        IsSha256Hex(Sha256) &&
        UpdateSignatureVerifier.VerifySignatureMetadata(
            Tag,
            GetPackageFileName(Tag, PackageArch),
            PackageSize,
            Sha256!,
            Signature,
            TrustedPublicKeys);

    internal bool CanInstall => DownloadCandidates.Count > 0 && IsSha256Hex(Sha256) && HasVerifiedSignature;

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

    public string PackageDescription =>
        $"Windows {(string.Equals(PackageArch, "arm64", StringComparison.OrdinalIgnoreCase) ? "ARM64" : "x64")} · {PackageSize / 1048576.0:0.0} MB";

    internal static string FormatTag(Version version) =>
        $"v{version.Major:D2}-{version.Minor:D2}-{version.Build:D2}.{version.Revision:D3}";

    internal static string GetGitHubPackageDownloadUrl(string tag, string packageArch = "x64") =>
        $"https://github.com/zfdang/remote-buddy-windows/releases/download/{tag}/{GetPackageFileName(tag, packageArch)}";

    internal IReadOnlyList<WindowsReleaseNoteSection> GetReleaseNotesSections(string? installedVersion)
    {
        Version? installed = string.IsNullOrWhiteSpace(installedVersion) ? null : ParseVersion(installedVersion);

        if (RecentReleases is { Count: > 0 })
        {
            var sections = RecentReleases
                .Where(entry => entry.Version.CompareTo(Version) <= 0 &&
                    (installed is null || entry.Version.CompareTo(installed) > 0) &&
                    !string.IsNullOrWhiteSpace(entry.Notes))
                .OrderByDescending(entry => entry.Version)
                .Select(entry =>
                {
                    bool isCurrentTag = string.Equals(entry.Tag, Tag, StringComparison.OrdinalIgnoreCase);
                    return isCurrentTag
                        ? new WindowsReleaseNoteSection(
                            entry.Tag,
                            PublishedAt ?? entry.PublishedAt,
                            !string.IsNullOrWhiteSpace(ReleaseNotes) ? ReleaseNotes : entry.Notes)
                        : new WindowsReleaseNoteSection(entry.Tag, entry.PublishedAt, entry.Notes);
                })
                .ToList();

            if (!string.IsNullOrWhiteSpace(ReleaseNotes) &&
                !sections.Any(s => string.Equals(s.Tag, Tag, StringComparison.OrdinalIgnoreCase)))
            {
                sections.Insert(0, new WindowsReleaseNoteSection(Tag, PublishedAt, ReleaseNotes));
            }

            if (sections.Count > 0)
                return sections;
        }

        if (!string.IsNullOrWhiteSpace(ReleaseNotes))
            return [new WindowsReleaseNoteSection(Tag, PublishedAt, ReleaseNotes)];

        return Array.Empty<WindowsReleaseNoteSection>();
    }

    internal string GetChangelogUrl(string? installedVersion)
    {
        if (!string.IsNullOrWhiteSpace(installedVersion) &&
            ParseVersion(installedVersion) is { } installed &&
            installed.CompareTo(Version) < 0)
        {
            return $"https://github.com/zfdang/remote-buddy-windows/compare/{FormatTag(installed)}...{Tag}";
        }

        return ReleasesUrl ?? $"https://github.com/zfdang/remote-buddy-windows/releases/tag/{Tag}";
    }

    internal static WindowsRelease? MergeOfficialWithGitHubBackup(WindowsRelease? site, WindowsRelease? github)
    {
        if (site is null) return github;
        if (site.HasDigestConflict) return site;

        if (github is not null &&
            string.Equals(github.PackageArch, site.PackageArch, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(github.Tag, site.Tag, StringComparison.OrdinalIgnoreCase))
        {
            if (site.Sha256 is not null && github.Sha256 is not null &&
                !string.Equals(site.Sha256, github.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return site with { Sha256 = null, HasDigestConflict = true };
            }

            return site with
            {
                Sha256 = site.Sha256 ?? github.Sha256,
                BackupDownloadUrl = site.BackupDownloadUrl ?? github.DownloadUrl,
                PublishedAt = site.PublishedAt ?? github.PublishedAt,
                ReleaseNotes = site.ReleaseNotes ?? github.ReleaseNotes,
                ReleasesUrl = site.ReleasesUrl ?? github.ReleasesUrl,
                Signature = site.Signature ?? github.Signature,
                SignatureUrl = site.SignatureUrl ?? github.SignatureUrl,
                TrustedPublicKeys = site.TrustedPublicKeys ?? github.TrustedPublicKeys
            };
        }

        if (site.Sha256 is not null && site.BackupDownloadUrl is null)
        {
            return site with
            {
                BackupDownloadUrl = TrustedDownloadUrl(GetGitHubPackageDownloadUrl(site.Tag, site.PackageArch))
            };
        }

        return site;
    }

    internal static async Task<WindowsRelease> FetchAsync(CancellationToken cancellationToken)
    {
        string packageArch = CurrentPackageArch;
        var site = await FetchSourceAsync(ManifestUrl, el => Parse(el, packageArch), cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        WindowsRelease? github = null;
        if (site is null || (!site.HasDigestConflict && (site.Sha256 is null || site.Signature is null)))
        {
            github = await FetchSourceAsync(GitHubReleaseUrl, el => ParseGitHubRelease(el, packageArch), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }

        var merged = MergeOfficialWithGitHubBackup(site, github)
            ?? throw new HttpRequestException("Neither the Windows download manifest nor the official GitHub release was available.");

        if (merged.Signature is null && merged.Sha256 is not null && merged.SignatureUrl is not null)
        {
            var fetchedSig = await FetchSignatureAssetAsync(
                merged.SignatureUrl,
                merged.Tag,
                GetPackageFileName(merged.Tag, merged.PackageArch),
                merged.PackageSize,
                merged.Sha256,
                cancellationToken).ConfigureAwait(false);
            if (fetchedSig is not null)
            {
                merged = merged with { Signature = fetchedSig };
            }
        }

        return merged;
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
                if (!release.HasVerifiedSignature)
                    throw new InvalidDataException("Update package ECDSA signature verification failed.");
                UpdateSignatureVerifier.VerifyZipSignedFiles(partPath, release.Signature!);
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

    private static async Task<WindowsUpdateSignature?> FetchSignatureAssetAsync(
        string url,
        string tag,
        string packageName,
        long packageSize,
        string packageSha256,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var currentUri = new Uri(url);
            if (!IsTrustedDownloadUri(currentUri))
                throw new HttpRequestException($"Blocked untrusted signature asset host: {currentUri.Host}");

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
                        if (!IsTrustedDownloadUri(nextUri))
                            throw new HttpRequestException($"Blocked untrusted signature redirect host: {nextUri.Host}");
                        currentUri = nextUri;
                        continue;
                    }
                    break;
                }

                if (response == null)
                    throw new HttpRequestException("Exceeded maximum signature redirects.");

                response.EnsureSuccessStatusCode();
                await response.Content.LoadIntoBufferAsync(MaxManifestBytes, deadline.Token).ConfigureAwait(false);
                using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
                using var json = await JsonDocument.ParseAsync(stream, cancellationToken: deadline.Token).ConfigureAwait(false);
                return UpdateSignatureVerifier.ParseReleaseSignatureAsset(
                    json.RootElement, tag, packageName, packageSize, packageSha256);
            }
            finally
            {
                response?.Dispose();
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or JsonException or
            OperationCanceledException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            AppLogger.Warn($"Windows update signature asset unavailable or invalid: {ex.Message}", "WindowsRelease");
            return null;
        }
    }

    internal static WindowsRelease ParseGitHubRelease(JsonElement release, string packageArch = "x64")
    {
        string arch = NormalizePackageArch(packageArch);
        string? tag = release.GetProperty("tag_name").GetString();
        Version version = RequireCanonicalTag(tag);
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())
            throw new InvalidDataException("The GitHub release is not a published stable version.");

        DateTimeOffset? publishedAt = ParsePublishedAt(release, "published_at");
        string? notes = NormalizeReleaseNotes(ReadString(release, "body"));
        string? releasesUrl = TrustedReleasesUrl(ReadString(release, "html_url"));

        string name = GetPackageFileName(tag!, arch);
        string sigName = GetSignatureFileName(tag!, arch);
        long matchedSize = 0;
        string? matchedUrl = null;
        string? matchedSha = null;
        string? signatureUrl = null;
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            string? assetName = asset.GetProperty("name").GetString();
            if (assetName == name)
            {
                long size = asset.GetProperty("size").GetInt64();
                if (size <= 0) continue;
                matchedSize = size;
                matchedUrl = TrustedDownloadUrl(ReadString(asset, "browser_download_url"));
                matchedSha = NormalizeSha256(ReadString(asset, "digest"));
            }
            else if (assetName == sigName)
            {
                long sigSize = asset.GetProperty("size").GetInt64();
                if (sigSize > 0 && sigSize <= MaxManifestBytes)
                {
                    signatureUrl = TrustedDownloadUrl(ReadString(asset, "browser_download_url"));
                }
            }
        }
        if (matchedSize <= 0)
            throw new InvalidDataException($"The GitHub release has no matching Windows {arch} package.");

        return new WindowsRelease(
            tag!, matchedSize, version, FromGitHub: true, matchedUrl, matchedSha,
            PublishedAt: publishedAt,
            ReleaseNotes: notes,
            ReleasesUrl: releasesUrl,
            SignatureUrl: signatureUrl,
            PackageArch: arch);
    }

    internal static WindowsRelease Parse(JsonElement manifest, string packageArch = "x64")
    {
        string arch = NormalizePackageArch(packageArch);
        string? tag = manifest.GetProperty("tag").GetString();
        Version version = RequireCanonicalTag(tag);

        if (!manifest.GetProperty("packages").TryGetProperty(arch, out var package))
            throw new InvalidDataException($"The Windows manifest has no matching {arch} package.");

        string? name = package.GetProperty("name").GetString();
        long size = package.GetProperty("size").GetInt64();
        if (name != GetPackageFileName(tag!, arch) || size <= 0)
        {
            throw new InvalidDataException($"Invalid Windows {arch} package metadata.");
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
        WindowsUpdateSignature? signature = null;
        if (package.TryGetProperty("signature", out var sigElement) && sigElement.ValueKind != JsonValueKind.Null)
        {
            try
            {
                signature = UpdateSignatureVerifier.ParseManifestSignature(sigElement);
            }
            catch (InvalidDataException ex)
            {
                AppLogger.Warn($"Ignoring invalid update signature in website manifest: {ex.Message}", "WindowsRelease");
            }
        }
        DateTimeOffset? publishedAt = ParsePublishedAt(manifest, "publishedAt");
        string? notes = NormalizeReleaseNotes(ReadString(manifest, "notes"));
        var recentReleases = ParseRecentReleases(manifest);
        string? releasesUrl = TrustedReleasesUrl(ReadString(manifest, "releasesUrl"));
        return new WindowsRelease(
            tag!, size, version, FromGitHub: false, url, sha, HasDigestConflict: hasConflict,
            PublishedAt: publishedAt,
            ReleaseNotes: notes,
            RecentReleases: recentReleases,
            ReleasesUrl: releasesUrl,
            Signature: signature,
            PackageArch: arch);
    }

    internal static string? NormalizeReleaseNotes(string? raw, int maxChars = MaxReleaseNotesChars)
    {
        if (string.IsNullOrWhiteSpace(raw) || maxChars <= 0) return null;

        string normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var lines = normalized.Split('\n');
        var cleaned = new List<string>(lines.Length);
        bool previousBlank = true;

        foreach (string rawLine in lines)
        {
            string filtered = new(rawLine.Where(static c => c == '\t' || (c >= ' ' && c != '\u007F')).ToArray());
            string trimmed = filtered.Trim();

            if (trimmed.Length == 0)
            {
                if (!previousBlank)
                {
                    cleaned.Add(string.Empty);
                    previousBlank = true;
                }
                continue;
            }

            if (trimmed.StartsWith("Remote Buddy for Windows automated release ", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "## What's Changed", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("**Full Changelog**:", StringComparison.OrdinalIgnoreCase) ||
                StandaloneCompareLinkRegex.IsMatch(trimmed))
            {
                continue;
            }

            string line = filtered.TrimEnd();
            if (trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                int index = line.IndexOf('*');
                if (index >= 0)
                    line = string.Concat(line.AsSpan(0, index), "-", line.AsSpan(index + 1));
            }

            line = GitHubPrSuffixRegex.Replace(line, " (#$1)");
            line = MarkdownLinkRegex.Replace(line, "$1");
            line = MarkdownEscapeRegex.Replace(line, "$1");
            line = line.TrimEnd();
            if (line.Length == 0) continue;

            cleaned.Add(line);
            previousBlank = false;
        }

        while (cleaned.Count > 0 && cleaned[^1].Length == 0)
            cleaned.RemoveAt(cleaned.Count - 1);

        if (cleaned.Count == 0) return null;

        string result = string.Join('\n', cleaned).Trim();
        if (result.Length == 0) return null;
        if (result.Length > maxChars)
            result = result[..Math.Max(1, maxChars - 1)].TrimEnd() + "…";
        return result;
    }

    private static DateTimeOffset? ParsePublishedAt(JsonElement element, string propertyName)
    {
        string? raw = ReadString(element, propertyName);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return DateTimeOffset.TryParse(
            raw.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value)
            ? value
            : null;
    }

    private static string? TrustedReleasesUrl(string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsTrustedUpdateUri(uri))
            return null;
        if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            return null;
        return uri.AbsolutePath.StartsWith("/zfdang/remote-buddy-windows/releases/", StringComparison.OrdinalIgnoreCase)
            ? url
            : null;
    }

    private static IReadOnlyList<WindowsReleaseNoteEntry>? ParseRecentReleases(JsonElement manifest)
    {
        if (!manifest.TryGetProperty("recentReleases", out var array) || array.ValueKind != JsonValueKind.Array)
            return null;

        var entries = new List<WindowsReleaseNoteEntry>();
        var seenTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            string? tag = ReadString(item, "tag");
            if (!TryParseCanonicalTag(tag, out var version) || !seenTags.Add(tag!)) continue;
            string? notes = NormalizeReleaseNotes(ReadString(item, "notes"));
            if (notes is null) continue;
            DateTimeOffset? publishedAt = ParsePublishedAt(item, "publishedAt");
            entries.Add(new WindowsReleaseNoteEntry(tag!, version, publishedAt, notes));
            if (entries.Count >= MaxRecentReleases) break;
        }

        if (entries.Count == 0) return null;
        entries.Sort(static (a, b) => b.Version.CompareTo(a.Version));
        return entries;
    }

    private static bool TryParseCanonicalTag(string? tag, out Version version)
    {
        if (tag is { Length: 13 } && ParseVersion(tag) is { } parsed &&
            string.Equals(FormatTag(parsed), tag, StringComparison.OrdinalIgnoreCase))
        {
            version = parsed;
            return true;
        }
        version = null!;
        return false;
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
