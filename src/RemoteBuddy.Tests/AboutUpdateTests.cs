// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Platform.Windows.Input;
using Xunit;

namespace RemoteBuddy.Tests;

public class AboutUpdateTests
{
    private static readonly WindowsRelease Published = new(
        "v26-11-24.117", 76539880, new Version(26, 11, 24, 117),
        DownloadUrl: "https://remote.zfdang.com/downloads/Remote_Buddy_Windows_v26-11-24.117_x64.zip");

    [Fact]
    public void ManifestMatchesTheAssemblyVersionAndRejectsAnUnrelatedPackage()
    {
        using var json = JsonDocument.Parse("""
            {
              "tag": "v26-11-24.117",
              "packages": {
                "x64": { "name": "Remote_Buddy_Windows_v26-11-24.117_x64.zip", "size": 76539880 }
              }
            }
            """);
        Assert.Equal(Published, WindowsRelease.Parse(json.RootElement));
        Assert.Equal(Published.Version, WindowsRelease.ParseVersion("v26.11.24.117"));
        Assert.Equal(Published.Version, WindowsRelease.ParseVersion("v26.11.24.1117"));
        Assert.Equal("v26-11-24.117", WindowsRelease.FormatTag(Published.Version));
        Assert.Equal("v26-01-02.009", WindowsRelease.FormatTag(new Version(26, 1, 2, 9)));
        Assert.Null(WindowsRelease.ParseVersion("v1.0.0"));

        using var wrongPackage = JsonDocument.Parse("""
            { "tag": "v26-11-24.117", "packages": { "x64": { "name": "other.zip", "size": 1 } } }
            """);
        Assert.Throws<InvalidDataException>(() => WindowsRelease.Parse(wrongPackage.RootElement));
    }

    [Fact]
    public void OfficialWebsiteIsPreferredAndGithubIsOnlyBackup()
    {
        using var json = JsonDocument.Parse($$"""
            {"tag_name":"v26-11-25.118","draft":false,"prerelease":false,"assets":[
              {"name":"unrelated.zip","size":100},
              {"name":"Remote_Buddy_Windows_v26-11-25.118_x64.zip","size":76539880,
               "browser_download_url":"{{DownloadUrl}}","digest":"sha256:{{SampleSha256}}"}
            ]}
            """);
        var github = WindowsRelease.ParseGitHubRelease(json.RootElement);

        Assert.Same(Published, WindowsRelease.MergeOfficialWithGitHubBackup(Published, github));
        Assert.Same(github, WindowsRelease.MergeOfficialWithGitHubBackup(null, github));
        Assert.Same(Published, WindowsRelease.MergeOfficialWithGitHubBackup(Published, null));
        Assert.Equal("https://github.com/zfdang/remote-buddy-windows/releases/tag/v26-11-25.118", github.DownloadPage);

        var withBackup = WithTestSignature(Published with { Sha256 = SampleSha256, BackupDownloadUrl = DownloadUrl });
        Assert.Equal(
            new[] { Published.DownloadUrl!, DownloadUrl },
            withBackup.DownloadCandidates);
        Assert.True(withBackup.CanInstall);
        Assert.Equal(
            new[] { Published.DownloadUrl! },
            (withBackup with { BackupDownloadUrl = Published.DownloadUrl! }).DownloadCandidates);
    }

    [Theory]
    [InlineData("https", "remote.zfdang.com", true)]
    [InlineData("https", "api.github.com", true)]
    [InlineData("https", "github.com", true)]
    [InlineData("http", "remote.zfdang.com", false)]
    [InlineData("https", "example.org", false)]
    [InlineData("https", "remote.zfdang.com.example.org", false)]
    public void UpdateUriValidation_AllowsOnlyTrustedHttpsHosts(string scheme, string host, bool expected)
    {
        var uri = new UriBuilder(scheme, host) { Path = "/downloads/windows-latest.json" }.Uri;
        Assert.Equal(expected, WindowsRelease.IsTrustedUpdateUri(uri));
        Assert.False(WindowsRelease.IsTrustedUpdateUri(null));
        Assert.False(WindowsRelease.IsTrustedUpdateUri(new Uri("/downloads/windows-latest.json", UriKind.Relative)));
        Assert.False(WindowsRelease.IsTrustedUpdateUri(new UriBuilder("https", "remote.zfdang.com", 8443, "/downloads/windows-latest.json").Uri));
        Assert.False(WindowsRelease.IsTrustedUpdateUri(new UriBuilder("https", "remote.zfdang.com") { UserName = "tester", Path = "/downloads/windows-latest.json" }.Uri));
    }

    [Fact]
    public async Task DisablingRemindersDiscardsAnInflightResultAndPersistsWhileManualChecksStillWork()
    {
        var path = Path.Combine(Path.GetTempPath(), $"remote-buddy-update-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var automaticResult = new TaskCompletionSource<WindowsRelease>();
            var checks = new List<CancellationToken>();
            var vm = new AboutViewModel(config, token =>
            {
                checks.Add(token);
                return checks.Count == 1 ? automaticResult.Task : Task.FromResult(Published);
            }) { AppVersion = "v26.11.24.116" };

            Task automaticCheck = vm.SetUpdatePageActiveAsync(true);
            Assert.Single(checks);

            vm.ReceiveUpdateNotifications = false;
            Assert.True(checks[0].IsCancellationRequested);
            automaticResult.SetResult(Published);
            await automaticCheck;
            Assert.False(vm.HasAvailableRelease);
            Assert.False(new ConfigService(path).Current.ReceiveUpdateNotifications);

            await vm.SetUpdatePageActiveAsync(false);
            await vm.SetUpdatePageActiveAsync(true);
            Assert.Single(checks);

            await vm.CheckForUpdatesCommand.ExecuteAsync(null);
            Assert.Equal(2, checks.Count);
            Assert.Equal(Published, vm.AvailableRelease);
            Assert.Equal("官网最新版本 v26-11-24.117", vm.AvailableVersionText);
            Assert.True(vm.HasUpdateBadge);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".bak");
        }
    }

    [Fact]
    public async Task EnteringAboutChecksOncePerVisitWhenRemindersAreEnabled()
    {
        int checks = 0;
        var vm = new AboutViewModel(null, _ =>
        {
            checks++;
            return Task.FromResult(Published);
        }) { AppVersion = "v26.11.24.116" };

        await vm.SetUpdatePageActiveAsync(true);
        Assert.Equal(Published, vm.AvailableRelease);
        await vm.SetUpdatePageActiveAsync(true);
        Assert.Equal(1, checks);

        await vm.SetUpdatePageActiveAsync(false);
        Assert.False(vm.HasAvailableRelease);
        await vm.SetUpdatePageActiveAsync(true);
        Assert.Equal(2, checks);
        Assert.Equal(Published, vm.AvailableRelease);
    }

    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, 0)]
    public async Task StartupAndEachAboutVisitCheckOnlyWhenRemindersAreEnabled(bool enabled, int expectedChecks)
    {
        int checks = 0;
        var vm = new AboutViewModel(null, _ =>
        {
            checks++;
            return Task.FromResult(Published);
        }) { AppVersion = "v26.11.24.116", ReceiveUpdateNotifications = enabled };

        await vm.CheckForUpdateReminderAsync();
        Assert.Equal(enabled, vm.HasUpdateBadge);

        await vm.SetUpdatePageActiveAsync(true);
        await vm.SetUpdatePageActiveAsync(false);
        await vm.SetUpdatePageActiveAsync(true);
        Assert.Equal(expectedChecks, checks);
    }

    [Fact]
    public async Task SidebarBadgeRemainsVisibleAfterLeavingAboutUntilNoNewerReleaseIsAvailable()
    {
        var vm = new AboutViewModel(null, _ => Task.FromResult(Published)) { AppVersion = "v26.11.24.116" };

        await vm.SetUpdatePageActiveAsync(true);
        Assert.True(vm.HasUpdateBadge);
        await vm.SetUpdatePageActiveAsync(false);
        Assert.True(vm.HasUpdateBadge);
        Assert.False(vm.HasAvailableRelease);

        vm.AppVersion = "v26.11.24.117";
        await vm.SetUpdatePageActiveAsync(true);
        Assert.False(vm.HasUpdateBadge);
        Assert.False(vm.HasAvailableRelease);
    }

    [Fact]
    public async Task ManualCheckRestoresTheSidebarBadgeAfterTurningOffAutomaticReminders()
    {
        var vm = new AboutViewModel(null, _ => Task.FromResult(Published)) { AppVersion = "v26.11.24.116" };

        await vm.SetUpdatePageActiveAsync(true);
        Assert.True(vm.HasUpdateBadge);

        vm.ReceiveUpdateNotifications = false;
        Assert.False(vm.HasUpdateBadge);
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.True(vm.HasAvailableRelease);
        Assert.True(vm.HasUpdateBadge);
        await vm.SetUpdatePageActiveAsync(false);
        Assert.True(vm.HasUpdateBadge);
    }

    [Theory]
    [InlineData("v26-11-25.152", "v26.11.26.169", false, "当前版本高于官网已发布版本。")]
    [InlineData("v26-11-25.152", "v26-11-26.169", false, "当前版本高于官网已发布版本。")]
    [InlineData("v26-11-26.168", "v26.11.26.169", false, "当前版本高于官网已发布版本。")]
    [InlineData("v26-11-26.169", "v26.11.26.169", false, "已是最新版本。")]
    [InlineData("V26-11-26.169", "v26.11.26.169", false, "已是最新版本。")]
    [InlineData("v26-11-26.170", "v26.11.26.169", true, "")]
    [InlineData("v26-11-26.170", "v1.0.0", false, "当前构建没有可比较的正式版本号。")]
    public async Task OnlyNewerReleaseShowsDownloadAndBadge(
        string tag, string installedVersion, bool expectUpdate, string manualStatus)
    {
        var manifest = JsonSerializer.SerializeToElement(new
        {
            tag,
            packages = new { x64 = new { name = $"Remote_Buddy_Windows_{tag}_x64.zip", size = 72116327 } }
        });
        var release = WindowsRelease.Parse(manifest);
        var vm = new AboutViewModel(null, _ => Task.FromResult(release)) { AppVersion = installedVersion };

        await vm.CheckForUpdateReminderAsync();
        Assert.Equal(expectUpdate, vm.HasUpdateBadge);
        Assert.Equal(expectUpdate, vm.HasAvailableRelease);
        Assert.Empty(vm.UpdateStatus);
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);

        Assert.Equal(expectUpdate, vm.HasUpdateBadge);
        Assert.Equal(expectUpdate, vm.HasAvailableRelease);
        Assert.Equal(expectUpdate ? "官网最新版本 v26-11-26.170" : string.Empty, vm.AvailableVersionText);
        Assert.Equal(manualStatus, vm.UpdateStatus);
    }

    [Fact]
    public async Task ManualCheckDistinguishesCurrentVersionAndNetworkFailure()
    {
        var vm = new AboutViewModel(null, _ => Task.FromResult(Published)) { AppVersion = "v26.11.24.117" };
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal("已是最新版本。", vm.UpdateStatus);
        Assert.False(vm.HasAvailableRelease);

        var unavailable = new AboutViewModel(null, _ => Task.FromException<WindowsRelease>(new HttpRequestException()))
        { AppVersion = "v26.11.24.116" };
        await unavailable.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.Equal("检查更新失败，请重试。", unavailable.UpdateStatus);
        Assert.False(unavailable.HasAvailableRelease);
    }

    private const string SampleSha256 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string DownloadUrl = "https://github.com/zfdang/remote-buddy-windows/releases/download/v26-11-25.118/Remote_Buddy_Windows_v26-11-25.118_x64.zip";

    [Fact]
    public void GitHubReleaseProvidesDirectDownloadUrlAndDigest()
    {
        string signatureUrl = DownloadUrl.Replace(".zip", ".sig.json", StringComparison.Ordinal);
        using var json = JsonDocument.Parse($$"""
            {"tag_name":"v26-11-25.118","draft":false,"prerelease":false,"assets":[
              {"name":"Remote_Buddy_Windows_v26-11-25.118_x64.zip","size":76539880,
               "browser_download_url":"{{DownloadUrl}}","digest":"sha256:{{SampleSha256.ToUpperInvariant()}}"},
              {"name":"Remote_Buddy_Windows_v26-11-25.118_x64.sig.json","size":512,
               "browser_download_url":"{{signatureUrl}}"}
            ]}
            """);
        var release = WindowsRelease.ParseGitHubRelease(json.RootElement);

        Assert.False(release.CanInstall);
        Assert.Equal(DownloadUrl, release.DownloadUrl);
        Assert.Equal(signatureUrl, release.SignatureUrl);
        Assert.Equal(SampleSha256, release.Sha256);
        Assert.True(WithTestSignature(release).CanInstall);
    }

    [Fact]
    public void UntrustedOrMalformedDownloadMetadataDisablesOneClickInstall()
    {
        using var untrusted = JsonDocument.Parse($$"""
            {"tag_name":"v26-11-25.118","draft":false,"prerelease":false,"assets":[
              {"name":"Remote_Buddy_Windows_v26-11-25.118_x64.zip","size":76539880,
               "browser_download_url":"https://evil.example/package.zip","digest":"sha256:{{SampleSha256}}"}
            ]}
            """);
        Assert.False(WindowsRelease.ParseGitHubRelease(untrusted.RootElement).CanInstall);

        using var invalidDigest = JsonDocument.Parse("""
            {"tag":"v26-11-24.117","packages":{"x64":{
              "name":"Remote_Buddy_Windows_v26-11-24.117_x64.zip","size":76539880,
              "url":"https://remote.zfdang.com/downloads/Remote_Buddy_Windows_v26-11-24.117_x64.zip",
              "sha256":"not-a-sha256"}}}
            """);
        Assert.False(WindowsRelease.Parse(invalidDigest.RootElement).CanInstall);

        var manifest = JsonSerializer.SerializeToElement(new
        {
            tag = "v26-11-24.117",
            packages = new
            {
                x64 = new
                {
                    name = "Remote_Buddy_Windows_v26-11-24.117_x64.zip",
                    size = 76539880,
                    url = "https://remote.zfdang.com/downloads/Remote_Buddy_Windows_v26-11-24.117_x64.zip",
                    sha256 = SampleSha256
                }
            }
        });
        Assert.False(WindowsRelease.Parse(manifest).CanInstall);

        var (signature, keys) = CreateTestSignature("v26-11-24.117", 76539880, SampleSha256);
        var signedManifest = JsonSerializer.SerializeToElement(new
        {
            tag = "v26-11-24.117",
            packages = new
            {
                x64 = new
                {
                    name = "Remote_Buddy_Windows_v26-11-24.117_x64.zip",
                    size = 76539880,
                    url = Published.DownloadUrl,
                    sha256 = SampleSha256,
                    signature = new
                    {
                        version = signature.Version,
                        algorithm = signature.Algorithm,
                        keyId = signature.KeyId,
                        files = signature.Files,
                        value = signature.Value
                    }
                }
            }
        });
        var parsed = WindowsRelease.Parse(signedManifest) with { TrustedPublicKeys = keys };
        Assert.True(parsed.CanInstall);
    }

    [Fact]
    public void WebsiteManifestSupportsDigestFieldFromOfficialMirror()
    {
        using var manifest = JsonDocument.Parse($$$$"""
            {"tag":"v26-11-24.117","packages":{"x64":{
              "name":"Remote_Buddy_Windows_v26-11-24.117_x64.zip","size":76539880,
              "digest":"sha256:{{{{SampleSha256.ToUpperInvariant()}}}}"}}}
            """);
        var site = WindowsRelease.Parse(manifest.RootElement);

        Assert.False(site.CanInstall);
        Assert.True(WithTestSignature(site).CanInstall);
        Assert.Equal(SampleSha256, site.Sha256);
        Assert.Equal(
            new[] { "https://remote.zfdang.com/downloads/Remote_Buddy_Windows_v26-11-24.117_x64.zip" },
            site.DownloadCandidates);

        using var conflict = JsonDocument.Parse($$$$"""
            {"tag":"v26-11-24.117","packages":{"x64":{
              "name":"Remote_Buddy_Windows_v26-11-24.117_x64.zip","size":76539880,
              "sha256":"{{{{SampleSha256}}}}","digest":"sha256:{{{{new string('f', 64)}}}}"}}}
            """);
        Assert.False(WindowsRelease.Parse(conflict.RootElement).CanInstall);
    }

    [Fact]
    public void WebsiteManifestDerivesOfficialMirrorUrlEvenWithoutExplicitUrl()
    {
        using var manifest = JsonDocument.Parse("""
            {"tag":"v26-11-24.117","packages":{"x64":{
              "name":"Remote_Buddy_Windows_v26-11-24.117_x64.zip","size":76539880}}}
            """);
        var site = WindowsRelease.Parse(manifest.RootElement);

        Assert.Equal(
            "https://remote.zfdang.com/downloads/Remote_Buddy_Windows_v26-11-24.117_x64.zip",
            site.DownloadUrl);
        Assert.False(site.CanInstall);

        var withDigest = site with { Sha256 = SampleSha256, BackupDownloadUrl = "https://evil.example/package.zip" };
        Assert.False(withDigest.CanInstall);
        Assert.True(WithTestSignature(withDigest).CanInstall);
        Assert.Equal(new[] { site.DownloadUrl! }, withDigest.DownloadCandidates);
    }

    [Theory]
    [InlineData("https://release-assets.githubusercontent.com/github-production-release-asset/1", true)]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/1", true)]
    [InlineData("https://remote.zfdang.com/downloads/package.zip", true)]
    [InlineData("https://evil.example/package.zip", false)]
    [InlineData("http://github.com/package.zip", false)]
    public void TrustedDownloadHostsAreAllowlisted(string url, bool expected)
    {
        Assert.Equal(expected, WindowsRelease.IsTrustedDownloadUri(new Uri(url)));
    }

    [Fact]
    public void OneClickInstallRequiresVerifiableRelease()
    {
        var release = new WindowsRelease("v26-11-24.117", 76539880, new Version(26, 11, 24, 117));
        var vm = new AboutViewModel(null, _ => Task.FromResult(release)) { AppVersion = "v26.11.24.116" };
        Assert.False(vm.CanInstallUpdate);
    }

    [Fact]
    public void MergeOfficialWithGitHubBackupDerivesBackupUrlAndRejectsConflictingDigests()
    {
        var siteWithDigest = WithTestSignature(Published with { Sha256 = SampleSha256 });
        var mergedWithoutGithub = WindowsRelease.MergeOfficialWithGitHubBackup(siteWithDigest, null);
        Assert.NotNull(mergedWithoutGithub);
        Assert.True(mergedWithoutGithub!.CanInstall);
        Assert.Equal(
            new[]
            {
                siteWithDigest.DownloadUrl!,
                WindowsRelease.GetGitHubPackageDownloadUrl(siteWithDigest.Tag)
            },
            mergedWithoutGithub.DownloadCandidates);

        var differentTagGithub = new WindowsRelease(
            "v26-11-25.118", 76539880, new Version(26, 11, 25, 118),
            FromGitHub: true, DownloadUrl, new string('a', 64));
        var mergedWithDifferentTag = WindowsRelease.MergeOfficialWithGitHubBackup(siteWithDigest, differentTagGithub);
        Assert.Equal(
            WindowsRelease.GetGitHubPackageDownloadUrl(siteWithDigest.Tag),
            mergedWithDifferentTag!.BackupDownloadUrl);
        Assert.Equal(SampleSha256, mergedWithDifferentTag.Sha256);

        var conflictingGithub = siteWithDigest with
        {
            FromGitHub = true,
            DownloadUrl = "https://github.com/zfdang/remote-buddy-windows/releases/download/v26-11-24.117/Remote_Buddy_Windows_v26-11-24.117_x64.zip",
            Sha256 = new string('f', 64)
        };
        var conflictMerged = WindowsRelease.MergeOfficialWithGitHubBackup(siteWithDigest, conflictingGithub);
        Assert.NotNull(conflictMerged);
        Assert.True(conflictMerged!.HasDigestConflict);
        Assert.False(conflictMerged.CanInstall);

        var siteConflict = Published with { HasDigestConflict = true };
        var afterSiteConflict = WindowsRelease.MergeOfficialWithGitHubBackup(
            siteConflict,
            siteWithDigest with { FromGitHub = true, DownloadUrl = "https://github.com/zfdang/remote-buddy-windows/releases/download/v26-11-24.117/Remote_Buddy_Windows_v26-11-24.117_x64.zip" });
        Assert.False(afterSiteConflict!.CanInstall);
        Assert.True(afterSiteConflict.HasDigestConflict);
    }

    [Fact]
    public void WebsiteManifestConflictSetsHasDigestConflict()
    {
        using var conflict = JsonDocument.Parse($$$$"""
            {"tag":"v26-11-24.117","packages":{"x64":{
              "name":"Remote_Buddy_Windows_v26-11-24.117_x64.zip","size":76539880,
              "sha256":"{{{{SampleSha256}}}}","digest":"sha256:{{{{new string('f', 64)}}}}"}}}
            """);
        var site = WindowsRelease.Parse(conflict.RootElement);
        Assert.True(site.HasDigestConflict);
        Assert.Null(site.Sha256);
        Assert.False(site.CanInstall);
    }

    [Fact]
    public async Task AboutViewModelCanInstallRequiresApplyUpdateDelegate()
    {
        var verifiable = WithTestSignature(Published with { Sha256 = SampleSha256 });
        var withoutDelegate = new AboutViewModel(null, _ => Task.FromResult(verifiable)) { AppVersion = "v26.11.24.116" };
        await withoutDelegate.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.False(withoutDelegate.CanInstallUpdate);

        var withDelegate = new AboutViewModel(
            null,
            _ => Task.FromResult(verifiable),
            applyUpdate: (_, _, _) => Task.CompletedTask)
        {
            AppVersion = "v26.11.24.116"
        };
        await withDelegate.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.True(withDelegate.CanInstallUpdate);
    }

    [Fact]
    public async Task AboutViewModelPreservesInstallStateAcrossNavigationAndSupportsCancel()
    {
        var verifiable = WithTestSignature(Published with { Sha256 = SampleSha256 });
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = new AboutViewModel(
            null,
            _ => Task.FromResult(verifiable),
            applyUpdate: async (_, progress, ct) =>
            {
                progress.Report(42.4);
                started.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
            })
        {
            AppVersion = "v26.11.24.116"
        };

        await vm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.True(vm.CanInstallUpdate);

        Task installTask = vm.InstallUpdateCommand.ExecuteAsync(null);
        await started.Task;

        Assert.True(vm.IsInstallingUpdate);
        Assert.False(vm.CheckForUpdatesCommand.CanExecute(null));
        Assert.True(vm.CancelUpdateCommand.CanExecute(null));

        await vm.SetUpdatePageActiveAsync(false);
        await vm.SetUpdatePageActiveAsync(true);
        Assert.Same(verifiable, vm.AvailableRelease);
        Assert.True(vm.CancelUpdateCommand.CanExecute(null));

        vm.CancelPendingUpdate();
        await installTask;

        Assert.False(vm.IsInstallingUpdate);
        Assert.True(vm.CheckForUpdatesCommand.CanExecute(null));
        Assert.False(string.IsNullOrEmpty(vm.UpdateErrorText));
    }

    [Fact]
    public void NormalizeReleaseNotes_CleansStructuredAndLegacyFormatsAndTruncates()
    {
        string structured = """
            - [修复] render \<input\> & \[value\] ([abc1234](https://github.com/zfdang/remote-buddy-windows/commit/abc1234))
            - [新增] support \*wildcard\* notes ([def5678](https://github.com/zfdang/remote-buddy-windows/commit/def5678))

            [查看完整变化](https://github.com/zfdang/remote-buddy-windows/compare/v26-12-25.531...v26-12-25.538)
            """;
        Assert.Equal(
            "- [修复] render <input> & [value] (abc1234)\n- [新增] support *wildcard* notes (def5678)",
            WindowsRelease.NormalizeReleaseNotes(structured));

        string legacy = """
            Remote Buddy for Windows automated release v26-12-25.538.

            ## What's Changed
            * fix(app): prevent resume UI stalls by @zfdang in https://github.com/zfdang/remote-buddy-windows/pull/217


            **Full Changelog**: https://github.com/zfdang/remote-buddy-windows/compare/v26-12-25.531...v26-12-25.538
            """;
        Assert.Equal(
            "- fix(app): prevent resume UI stalls (#217)",
            WindowsRelease.NormalizeReleaseNotes(legacy));

        string boilerplateOnly = """
            Remote Buddy for Windows automated release v26-12-25.538.

            ## What's Changed
            **Full Changelog**: https://github.com/zfdang/remote-buddy-windows/compare/v26-12-25.531...v26-12-25.538
            """;
        Assert.Null(WindowsRelease.NormalizeReleaseNotes(boilerplateOnly));
        Assert.Null(WindowsRelease.NormalizeReleaseNotes("   \r\n\t  "));

        string controlChars = "- [修复] ok\u0007text\r\n\r\n\r\n- [新增] second";
        Assert.Equal("- [修复] oktext\n\n- [新增] second", WindowsRelease.NormalizeReleaseNotes(controlChars));

        string longText = "- " + new string('a', 50);
        string? truncated = WindowsRelease.NormalizeReleaseNotes(longText, maxChars: 20);
        Assert.NotNull(truncated);
        Assert.True(truncated!.Length <= 20);
        Assert.EndsWith("…", truncated);
    }

    [Fact]
    public void ParseManifestAndGitHubRelease_ReadNotesDatesAndFilterInvalidMetadata()
    {
        using var manifest = JsonDocument.Parse("""
            {
              "tag": "v26-12-25.538",
              "publishedAt": "2026-12-25T11:05:37Z",
              "releasesUrl": "https://evil.example/zfdang/remote-buddy-windows/releases/tag/v26-12-25.538",
              "notes": "- [修复] latest fix (1111111)",
              "recentReleases": [
                { "tag": "bad-tag", "notes": "- ignored" },
                { "tag": "v26-12-25.531", "publishedAt": "2026-12-25T05:04:02Z", "notes": "- [新增] previous feat (2222222)" },
                { "tag": "v26-12-25.538", "publishedAt": "2026-12-25T11:05:37Z", "notes": "- [修复] latest fix (1111111)" },
                { "tag": "v26-12-25.531", "notes": "- duplicate tag ignored" },
                { "tag": "v26-12-25.527", "publishedAt": "2026-12-25T04:24:54Z", "notes": "- [修复] older fix (3333333)" }
              ],
              "packages": {
                "x64": { "name": "Remote_Buddy_Windows_v26-12-25.538_x64.zip", "size": 82603741 }
              }
            }
            """);
        var site = WindowsRelease.Parse(manifest.RootElement);
        Assert.Equal(DateTimeOffset.Parse("2026-12-25T11:05:37Z"), site.PublishedAt);
        Assert.Equal("- [修复] latest fix (1111111)", site.ReleaseNotes);
        Assert.Null(site.ReleasesUrl);
        Assert.NotNull(site.RecentReleases);
        Assert.Equal(new[] { "v26-12-25.538", "v26-12-25.531", "v26-12-25.527" }, site.RecentReleases!.Select(r => r.Tag));

        var multiSections = site.GetReleaseNotesSections("v26.12.25.527");
        Assert.Equal(new[] { "v26-12-25.538", "v26-12-25.531" }, multiSections.Select(s => s.Tag));

        var singleSection = site.GetReleaseNotesSections("v26.12.25.531");
        Assert.Single(singleSection);
        Assert.Equal("v26-12-25.538", singleSection[0].Tag);

        Assert.Equal(
            "https://github.com/zfdang/remote-buddy-windows/compare/v26-12-25.527...v26-12-25.538",
            site.GetChangelogUrl("v26.12.25.527"));
        Assert.Equal(
            "https://github.com/zfdang/remote-buddy-windows/releases/tag/v26-12-25.538",
            site.GetChangelogUrl("v1.0.0"));

        using var gh = JsonDocument.Parse($$"""
            {
              "tag_name": "v26-12-25.538",
              "draft": false,
              "prerelease": false,
              "published_at": "2026-12-25T11:05:37Z",
              "html_url": "https://github.com/zfdang/remote-buddy-windows/releases/tag/v26-12-25.538",
              "body": "Remote Buddy for Windows automated release v26-12-25.538.\n\n## What's Changed\n* fix: stall by @zfdang in https://github.com/zfdang/remote-buddy-windows/pull/217",
              "assets": [
                {
                  "name": "Remote_Buddy_Windows_v26-12-25.538_x64.zip",
                  "size": 82603741,
                  "browser_download_url": "https://github.com/zfdang/remote-buddy-windows/releases/download/v26-12-25.538/Remote_Buddy_Windows_v26-12-25.538_x64.zip",
                  "digest": "sha256:{{SampleSha256}}"
                }
              ]
            }
            """);
        var github = WindowsRelease.ParseGitHubRelease(gh.RootElement);
        Assert.Equal(DateTimeOffset.Parse("2026-12-25T11:05:37Z"), github.PublishedAt);
        Assert.Equal("- fix: stall (#217)", github.ReleaseNotes);
        Assert.Equal("https://github.com/zfdang/remote-buddy-windows/releases/tag/v26-12-25.538", github.ReleasesUrl);

        var siteWithoutNotes = site with { PublishedAt = null, ReleaseNotes = null, RecentReleases = null, ReleasesUrl = null };
        var merged = WindowsRelease.MergeOfficialWithGitHubBackup(siteWithoutNotes, github);
        Assert.Equal(github.PublishedAt, merged!.PublishedAt);
        Assert.Equal(github.ReleaseNotes, merged.ReleaseNotes);
        Assert.Equal(github.ReleasesUrl, merged.ReleasesUrl);
    }

    [Fact]
    public async Task AboutViewModel_ExposesReleaseNotesDateAndChangelogUrlAcrossVersionUpgrade()
    {
        var release = new WindowsRelease(
            "v26-12-25.538",
            82603741,
            new Version(26, 12, 25, 538),
            PublishedAt: DateTimeOffset.Parse("2026-12-25T11:05:37Z"),
            ReleaseNotes: "- [修复] latest fix (1111111)",
            RecentReleases:
            [
                new WindowsReleaseNoteEntry(
                    "v26-12-25.531",
                    new Version(26, 12, 25, 531),
                    DateTimeOffset.Parse("2026-12-25T05:04:02Z"),
                    "- [新增] previous feat (2222222)")
            ]);

        var vm = new AboutViewModel(null, _ => Task.FromResult(release)) { AppVersion = "v26.12.25.527" };
        await vm.CheckForUpdatesCommand.ExecuteAsync(null);

        Assert.Contains(release.PublishedAt!.Value.ToLocalTime().ToString("yyyy-MM-dd"), vm.AvailablePackageText);
        Assert.True(vm.HasAvailableReleaseNotes);
        Assert.Equal(2, vm.AvailableReleaseNotes.Count);
        Assert.All(vm.AvailableReleaseNotes, item => Assert.True(item.ShowHeader));
        Assert.StartsWith("v26-12-25.538", vm.AvailableReleaseNotes[0].Header);
        Assert.StartsWith("v26-12-25.531", vm.AvailableReleaseNotes[1].Header);
        Assert.Equal("包含 2 个版本的更新", vm.AvailableReleaseNotesCountText);
        Assert.Equal(
            "https://github.com/zfdang/remote-buddy-windows/compare/v26-12-25.527...v26-12-25.538",
            vm.AvailableChangelogUrl);

        var changed = new List<string>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName != null) changed.Add(e.PropertyName); };
        vm.AppVersion = "v26.12.25.531";
        Assert.Contains(nameof(AboutViewModel.AvailableReleaseNotes), changed);
        Assert.Contains(nameof(AboutViewModel.AvailableChangelogUrl), changed);
        Assert.Single(vm.AvailableReleaseNotes);
        Assert.False(vm.AvailableReleaseNotes[0].ShowHeader);
        Assert.Equal(string.Empty, vm.AvailableReleaseNotesCountText);

        changed.Clear();
        vm.RefreshLocalization();
        Assert.Contains(nameof(AboutViewModel.AvailablePackageText), changed);
        Assert.Contains(nameof(AboutViewModel.AvailableReleaseNotes), changed);
        Assert.Contains(nameof(AboutViewModel.HasAvailableReleaseNotes), changed);
        Assert.Contains(nameof(AboutViewModel.AvailableReleaseNotesCountText), changed);
    }

    [Fact]
    public void GetReleaseNotesSections_PrefersTopLevelReleaseNotesForMatchingTag()
    {
        string fullNotes = "- [修复] full latest notes " + new string('x', 2100);
        string truncatedEntryNotes = "- [修复] truncated…";
        var entryDate = DateTimeOffset.Parse("2026-12-25T10:00:00Z");
        var topLevelDate = DateTimeOffset.Parse("2026-12-25T11:05:37Z");
        var release = new WindowsRelease(
            "v26-12-25.538",
            82603741,
            new Version(26, 12, 25, 538),
            PublishedAt: topLevelDate,
            ReleaseNotes: fullNotes,
            RecentReleases:
            [
                new WindowsReleaseNoteEntry("v26-12-25.538", new Version(26, 12, 25, 538), entryDate, truncatedEntryNotes),
                new WindowsReleaseNoteEntry("v26-12-25.531", new Version(26, 12, 25, 531), entryDate, "- [新增] earlier feat")
            ]);

        var sections = release.GetReleaseNotesSections("v26.12.25.527");
        Assert.Equal(2, sections.Count);
        Assert.Equal("v26-12-25.538", sections[0].Tag);
        Assert.Equal(topLevelDate, sections[0].PublishedAt);
        Assert.Equal(fullNotes, sections[0].Notes);
        Assert.Equal("v26-12-25.531", sections[1].Tag);
        Assert.Equal("- [新增] earlier feat", sections[1].Notes);
    }

    [Fact]
    public void SignatureVerificationRejectsMissingTamperedOrWrongKeySignatures()
    {
        var signed = WithTestSignature(Published with { Sha256 = SampleSha256 });
        Assert.True(signed.HasVerifiedSignature);
        Assert.True(signed.CanInstall);

        Assert.False((signed with { Signature = null }).HasVerifiedSignature);
        Assert.False((signed with { PackageSize = signed.PackageSize + 1 }).HasVerifiedSignature);
        Assert.False((signed with { Tag = "v26-11-24.118" }).HasVerifiedSignature);

        var (_, otherKeys) = CreateTestSignature(signed.Tag, signed.PackageSize, signed.Sha256!);
        Assert.False((signed with { TrustedPublicKeys = otherKeys }).HasVerifiedSignature);

        var sigAssetJson = JsonSerializer.SerializeToElement(new
        {
            version = signed.Signature!.Version,
            algorithm = signed.Signature.Algorithm,
            keyId = signed.Signature.KeyId,
            tag = signed.Tag,
            package = new
            {
                name = $"Remote_Buddy_Windows_{signed.Tag}_x64.zip",
                size = signed.PackageSize,
                sha256 = signed.Sha256
            },
            files = signed.Signature.Files,
            signature = signed.Signature.Value
        });
        var parsed = UpdateSignatureVerifier.ParseReleaseSignatureAsset(
            sigAssetJson,
            signed.Tag,
            $"Remote_Buddy_Windows_{signed.Tag}_x64.zip",
            signed.PackageSize,
            signed.Sha256!);
        Assert.Equal(signed.Signature.Value, parsed.Value);

        Assert.Throws<InvalidDataException>(() => UpdateSignatureVerifier.ParseReleaseSignatureAsset(
            sigAssetJson,
            signed.Tag,
            $"Remote_Buddy_Windows_{signed.Tag}_x64.zip",
            signed.PackageSize,
            new string('f', 64)));
    }

    [Fact]
    public void DualArch_ParsesArm64ManifestAndGitHubReleaseAndVerifiesSignature()
    {
        const string tag = "v26-12-29.700";
        const long size = 71234567;
        string arm64Url = $"https://github.com/zfdang/remote-buddy-windows/releases/download/{tag}/Remote_Buddy_Windows_{tag}_arm64.zip";

        using var manifestWithBoth = JsonDocument.Parse($$"""
            {
              "tag": "{{tag}}",
              "packages": {
                "x64": { "name": "Remote_Buddy_Windows_{{tag}}_x64.zip", "size": 76539880 },
                "arm64": { "name": "Remote_Buddy_Windows_{{tag}}_arm64.zip", "size": {{size}} }
              }
            }
            """);
        var arm64Release = WindowsRelease.Parse(manifestWithBoth.RootElement, "arm64");
        Assert.Equal("arm64", arm64Release.PackageArch);
        Assert.Contains("Windows ARM64", arm64Release.PackageDescription);
        Assert.Equal(
            $"https://remote.zfdang.com/downloads/Remote_Buddy_Windows_{tag}_arm64.zip",
            arm64Release.DownloadUrl);

        using var manifestX64Only = JsonDocument.Parse($$"""
            {
              "tag": "{{tag}}",
              "packages": {
                "x64": { "name": "Remote_Buddy_Windows_{{tag}}_x64.zip", "size": 76539880 }
              }
            }
            """);
        Assert.Throws<InvalidDataException>(() => WindowsRelease.Parse(manifestX64Only.RootElement, "arm64"));

        using var ghRelease = JsonDocument.Parse($$"""
            {"tag_name":"{{tag}}","draft":false,"prerelease":false,"assets":[
              {"name":"Remote_Buddy_Windows_{{tag}}_x64.zip","size":76539880,
               "browser_download_url":"https://github.com/zfdang/remote-buddy-windows/releases/download/{{tag}}/Remote_Buddy_Windows_{{tag}}_x64.zip","digest":"sha256:{{SampleSha256}}"},
              {"name":"Remote_Buddy_Windows_{{tag}}_arm64.zip","size":{{size}},
               "browser_download_url":"{{arm64Url}}","digest":"sha256:{{SampleSha256}}"},
              {"name":"Remote_Buddy_Windows_{{tag}}_arm64.sig.json","size":512,
               "browser_download_url":"{{arm64Url}}.sig.json"}
            ]}
            """);
        var ghArm64 = WindowsRelease.ParseGitHubRelease(ghRelease.RootElement, "arm64");
        Assert.Equal("arm64", ghArm64.PackageArch);
        Assert.Equal(arm64Url, ghArm64.DownloadUrl);
        Assert.Equal(size, ghArm64.PackageSize);

        var (sig, pubKeys) = CreateTestSignature(tag, size, SampleSha256, packageArch: "arm64");
        var signedArm64 = ghArm64 with { Signature = sig, TrustedPublicKeys = pubKeys };
        Assert.True(signedArm64.HasVerifiedSignature);
        Assert.True(signedArm64.CanInstall);
        var x64 = WindowsRelease.ParseGitHubRelease(ghRelease.RootElement, "x64");
        var site = arm64Release with { Sha256 = SampleSha256, Signature = sig, TrustedPublicKeys = pubKeys };
        var merged = WindowsRelease.MergeOfficialWithGitHubBackup(site, x64);
        Assert.Equal(WindowsRelease.GetGitHubPackageDownloadUrl(tag, "arm64"), merged!.BackupDownloadUrl);
        Assert.True(merged.CanInstall);
    }

    [Fact]
    public void AboutViewModel_FormatArchitectureDisplay_DistinguishesNativeAndEmulated()
    {
        Assert.Equal(
            RemoteBuddy.Core.Localization.AppLocalization.Get("About_Arch_X64"),
            AboutViewModel.FormatArchitectureDisplay(System.Runtime.InteropServices.Architecture.X64, System.Runtime.InteropServices.Architecture.X64));
        Assert.Equal(
            RemoteBuddy.Core.Localization.AppLocalization.Get("About_Arch_Arm64"),
            AboutViewModel.FormatArchitectureDisplay(System.Runtime.InteropServices.Architecture.Arm64, System.Runtime.InteropServices.Architecture.Arm64));
        Assert.Equal(
            RemoteBuddy.Core.Localization.AppLocalization.Get("About_Arch_X64OnArm64"),
            AboutViewModel.FormatArchitectureDisplay(System.Runtime.InteropServices.Architecture.X64, System.Runtime.InteropServices.Architecture.Arm64));
        Assert.Equal(
            RemoteBuddy.Core.Localization.AppLocalization.Get("About_Arch_X86"),
            AboutViewModel.FormatArchitectureDisplay(System.Runtime.InteropServices.Architecture.X86, System.Runtime.InteropServices.Architecture.X64));
    }

    private static (WindowsUpdateSignature Signature, IReadOnlyDictionary<string, string> PublicKeys) CreateTestSignature(
        string tag,
        long packageSize,
        string packageSha256,
        string keyId = UpdateSignatureVerifier.DefaultKeyId,
        string packageArch = "x64")
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string publicKeyBase64 = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [UpdatePackageApplier.ExeFileName] = new string('1', 64),
            [FridaGadgetAssets.DllFileName] = new string('2', 64)
        };
        byte[] payload = UpdateSignatureVerifier.BuildCanonicalPayload(
            keyId, tag, WindowsRelease.GetPackageFileName(tag, packageArch), packageSize, packageSha256, files);
        byte[] sigBytes = ecdsa.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        var signature = new WindowsUpdateSignature(
            UpdateSignatureVerifier.SupportedVersion,
            UpdateSignatureVerifier.SupportedAlgorithm,
            keyId,
            files,
            Convert.ToBase64String(sigBytes));
        return (signature, new Dictionary<string, string>(StringComparer.Ordinal) { [keyId] = publicKeyBase64 });
    }

    private static WindowsRelease WithTestSignature(WindowsRelease release)
    {
        var (signature, publicKeys) = CreateTestSignature(release.Tag, release.PackageSize, release.Sha256!);
        return release with { Signature = signature, TrustedPublicKeys = publicKeys };
    }

    [Fact]
    public async Task CheckUpdatesButtonText_ShowsCheckingStateWhileRequestIsInFlight()
    {
        var pending = new TaskCompletionSource<WindowsRelease>();
        var vm = new AboutViewModel(null, _ => pending.Task) { AppVersion = "v26.11.24.117" };

        Assert.Equal(RemoteBuddy.Core.Localization.AppLocalization.Get("About_CheckUpdates"), vm.CheckUpdatesButtonText);

        Task checkTask = vm.CheckForUpdatesCommand.ExecuteAsync(null);
        Assert.True(vm.IsCheckingForUpdates);
        Assert.Equal(RemoteBuddy.Core.Localization.AppLocalization.Get("About_Update_Checking"), vm.CheckUpdatesButtonText);

        pending.SetResult(Published);
        await checkTask;

        Assert.False(vm.IsCheckingForUpdates);
        Assert.Equal(RemoteBuddy.Core.Localization.AppLocalization.Get("About_CheckUpdates"), vm.CheckUpdatesButtonText);
    }
}
