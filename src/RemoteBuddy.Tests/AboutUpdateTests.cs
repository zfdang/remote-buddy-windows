// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Net.Http;
using System.Text.Json;
using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Config;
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

        Assert.Same(Published, WindowsRelease.PreferOfficialWithGithubBackup(Published, github));
        Assert.Same(github, WindowsRelease.PreferOfficialWithGithubBackup(null, github));
        Assert.Same(Published, WindowsRelease.PreferOfficialWithGithubBackup(Published, null));
        Assert.Equal("https://github.com/zfdang/remote-buddy-windows/releases/tag/v26-11-25.118", github.DownloadPage);

        var withBackup = Published with { Sha256 = SampleSha256, BackupDownloadUrl = DownloadUrl };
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
        using var json = JsonDocument.Parse($$"""
            {"tag_name":"v26-11-25.118","draft":false,"prerelease":false,"assets":[
              {"name":"Remote_Buddy_Windows_v26-11-25.118_x64.zip","size":76539880,
               "browser_download_url":"{{DownloadUrl}}","digest":"sha256:{{SampleSha256.ToUpperInvariant()}}"}
            ]}
            """);
        var release = WindowsRelease.ParseGitHubRelease(json.RootElement);

        Assert.True(release.CanInstall);
        Assert.Equal(DownloadUrl, release.DownloadUrl);
        Assert.Equal(SampleSha256, release.Sha256);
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
        Assert.True(WindowsRelease.Parse(manifest).CanInstall);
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

        Assert.True(site.CanInstall);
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
        Assert.True(withDigest.CanInstall);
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
        var siteWithDigest = Published with { Sha256 = SampleSha256 };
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
        var verifiable = Published with { Sha256 = SampleSha256 };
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
        var verifiable = Published with { Sha256 = SampleSha256 };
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
}
