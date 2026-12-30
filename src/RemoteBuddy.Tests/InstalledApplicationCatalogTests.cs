// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Security;
using RemoteBuddy.App.Services;
using Xunit;

namespace RemoteBuddy.Tests;

public class InstalledApplicationCatalogTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData(" ", false)]
    [InlineData("App/Entry", false)]
    [InlineData("App!Entry", false)]
    [InlineData("App.Entry", true)]
    public void ManifestApplicationRequiresALaunchablePackagedIdentity(string? id, bool valid)
    {
        var application = new System.Xml.Linq.XElement("Application");
        application.SetAttributeValue("Id", id);

        Assert.Equal(valid ? $"Vendor.Editor_abcd123456789!{id}" : null,
            InstalledApplicationCatalog.ResolvePackagedApplicationId("Vendor.Editor_abcd123456789", application));
    }

    [Fact]
    public void GetInstalledApplications_ReturnsWellFormedEntries()
    {
        // Call the internal catalog directly (InternalsVisibleTo is configured).
        // Do not assert NotEmpty: a minimal CI image may have no discoverable apps.
        var apps = InstalledApplicationCatalog.GetInstalledApplications(forceRefresh: true);

        foreach (var app in apps)
        {
            Assert.False(string.IsNullOrWhiteSpace(app.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(app.ExecutablePath));
            // Entries may live under WindowsApps, which a standard user cannot
            // stat; a rooted, .exe-suffixed path is all we can assert here.
            Assert.True(Path.IsPathRooted(app.ExecutablePath), $"Not a rooted path: {app.ExecutablePath}");
            Assert.True(string.Equals(Path.GetExtension(app.ExecutablePath), ".exe", StringComparison.OrdinalIgnoreCase),
                $"Not an executable: {app.ExecutablePath}");
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(@"C:\ProgramData\GitHub\HostedComputeAgent\hosted-compute-agent")]
    [InlineData(@"C:\Apps\Helper.dll")]
    [InlineData(@"relative\app.exe")]
    public void Add_RejectsInvalidOrNonExecutablePaths(string path)
    {
        var apps = new Dictionary<string, InstalledApplication>(StringComparer.OrdinalIgnoreCase);

        InstalledApplicationCatalog.Add(apps, new InstalledApplication("Invalid", path, "进程"));

        Assert.Empty(apps);
    }

    [Fact]
    public void Add_AcceptsNormalizedExePaths_AndPreservesFirstEntry()
    {
        var apps = new Dictionary<string, InstalledApplication>(StringComparer.OrdinalIgnoreCase);
        string rawPath = @"C:\Apps\Sub\..\Sample.EXE";
        string expectedPath = Path.GetFullPath(rawPath);

        InstalledApplicationCatalog.Add(apps, new InstalledApplication("Installed App", rawPath, "MSIX"));
        InstalledApplicationCatalog.Add(apps, new InstalledApplication("Running App", expectedPath.ToLowerInvariant(), "进程"));

        var entry = Assert.Single(apps).Value;
        Assert.Equal("Installed App", entry.DisplayName);
        Assert.Equal("MSIX", entry.Source);
        Assert.Equal(expectedPath, entry.ExecutablePath);
    }

    [Fact]
    public void MergeApplicationFamilies_KeepsRunningExeAndDropsRegistryLauncher()
    {
        // Mirrors WorkBuddy: a registry uninstall entry points at the launcher in
        // the install root, while the running process is the versioned real exe.
        string root = Path.Combine(Path.GetTempPath(), "WorkBuddy");
        var apps = new List<InstalledApplication>
        {
            new("WorkBuddy 5.12.2", Path.Combine(root, "WorkBuddy.exe"), "注册表"),
            new("WorkBuddy-app", Path.Combine(root, "versions", "5.12.2", "WorkBuddy-app.exe"), "进程"),
            new("Other App", Path.Combine(Path.GetTempPath(), "Other", "Other.exe"), "注册表")
        };

        InstalledApplicationCatalog.MergeApplicationFamilies(apps);

        var singleApp = Assert.Single(apps, app => app.DisplayName.Contains("WorkBuddy", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("进程", singleApp.Source);
        Assert.EndsWith("WorkBuddy-app.exe", singleApp.ExecutablePath);
        Assert.Contains(apps, app => app.DisplayName == "Other App");
    }

    [Fact]
    public void MergeApplicationFamilies_KeepsLauncher_WhenAppIsNotRunning()
    {
        string root = Path.Combine(Path.GetTempPath(), "WorkBuddy");
        var apps = new List<InstalledApplication>
        {
            new("WorkBuddy 5.12.2", Path.Combine(root, "WorkBuddy.exe"), "注册表")
        };

        InstalledApplicationCatalog.MergeApplicationFamilies(apps);

        Assert.Single(apps);
    }

    [Fact]
    public void ReadRegistrySubKeys_SkipsInaccessibleSubKeysAndContinues()
    {
        var apps = InstalledApplicationCatalog.ReadRegistrySubKeys(
            () => ["AppA", "SystemOnlyKey", "UnauthorizedKey", "DeletedKey", "AppB"],
            name => name switch
            {
                "SystemOnlyKey" => throw new SecurityException("Requested registry access is not allowed."),
                "UnauthorizedKey" => throw new UnauthorizedAccessException("Access denied."),
                "DeletedKey" => throw new IOException("Registry key deleted."),
                "AppA" => new InstalledApplication("App A", @"C:\Apps\AppA.exe", "注册表"),
                "AppB" => new InstalledApplication("App B", @"C:\Apps\AppB.exe", "注册表"),
                _ => null
            });

        Assert.Equal(2, apps.Count);
        Assert.Equal("App A", apps[0].DisplayName);
        Assert.Equal("App B", apps[1].DisplayName);
    }

    [Fact]
    public void ReadRegistrySubKeys_ReturnsEmptyWhenRootEnumerationThrowsSecurityException()
    {
        var apps = InstalledApplicationCatalog.ReadRegistrySubKeys(
            () => throw new SecurityException("Requested registry access is not allowed."),
            _ => new InstalledApplication("Should Not Be Called", @"C:\Apps\Never.exe", "注册表"));

        Assert.Empty(apps);
    }

    [Fact]
    public void TryGetCachedApplications_AndHasCachedEntries_RespectCacheExpiration()
    {
        var originalNow = InstalledApplicationCatalog.UtcNowProvider;
        var baseTime = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
        var seeded = new[]
        {
            new InstalledApplication("Sample App", @"C:\Apps\Sample.exe", "注册表")
        };

        try
        {
            InstalledApplicationCatalog.ClearCache();
            InstalledApplicationCatalog.SetCacheForTest(seeded, baseTime);

            InstalledApplicationCatalog.UtcNowProvider = () => baseTime + InstalledApplicationCatalog.CacheTtl - TimeSpan.FromSeconds(1);
            Assert.True(InstalledApplicationCatalog.HasCachedEntries);
            Assert.True(InstalledApplicationCatalog.TryGetCachedApplications(out var fresh));
            Assert.Same(seeded, fresh);

            InstalledApplicationCatalog.UtcNowProvider = () => baseTime + InstalledApplicationCatalog.CacheTtl;
            Assert.False(InstalledApplicationCatalog.HasCachedEntries);
            Assert.False(InstalledApplicationCatalog.TryGetCachedApplications(out var expired));
            Assert.Empty(expired);
        }
        finally
        {
            InstalledApplicationCatalog.UtcNowProvider = originalNow;
            InstalledApplicationCatalog.ClearCache();
        }
    }
}
