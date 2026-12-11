// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using RemoteBuddy.Core.Diagnostics;

namespace RemoteBuddy.App.Services;

internal sealed record WindowsRelease(string Tag, long PackageSize, Version Version, bool FromGitHub = false)
{
    internal const string DownloadsUrl = "https://remote.zfdang.com/downloads/#platform-windows";
    private const string ManifestUrl = "https://remote.zfdang.com/downloads/windows-latest.json";
    private const string GitHubReleaseUrl = "https://api.github.com/repos/zfdang/remote-buddy-windows/releases/latest";
    private const int MaxManifestBytes = 64 * 1024;
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(8)
    };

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

    public string DownloadPage => FromGitHub
        ? $"https://github.com/zfdang/remote-buddy-windows/releases/tag/{Tag}"
        : DownloadsUrl;

    public string PackageDescription => $"Windows x64 · {PackageSize / 1048576.0:0.0} MB";

    internal static string FormatTag(Version version) =>
        $"v{version.Major:D2}-{version.Minor:D2}-{version.Build:D2}.{version.Revision:D3}";

    internal static async Task<WindowsRelease> FetchAsync(CancellationToken cancellationToken)
    {
        var siteTask = FetchSourceAsync(ManifestUrl, Parse, cancellationToken);
        var githubTask = FetchSourceAsync(GitHubReleaseUrl, ParseGitHubRelease, cancellationToken);
        await Task.WhenAll(siteTask, githubTask).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return NewestAvailable(await siteTask.ConfigureAwait(false), await githubTask.ConfigureAwait(false))
            ?? throw new HttpRequestException("Neither the Windows download manifest nor the official GitHub release was available.");
    }

    internal static WindowsRelease? NewestAvailable(WindowsRelease? site, WindowsRelease? github) =>
        github != null && (site == null || github.Version > site.Version) ? github : site;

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
            if (size > 0) return new WindowsRelease(tag!, size, version, FromGitHub: true);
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

        return new WindowsRelease(tag!, size, version);
    }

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
