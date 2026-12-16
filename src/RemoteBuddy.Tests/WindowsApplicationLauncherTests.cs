// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public sealed class WindowsApplicationLauncherTests
{
    [Fact]
    public void PackagedApplicationUsesItsStableIdEvenWhenTheOldExecutableIsGone()
    {
        var profile = new CustomApplicationProfile
        {
            ApplicationUserModelId = "Vendor.Editor_abcd123456789!Editor",
            ExecutablePath = @"C:\Program Files\WindowsApps\Vendor.Editor_1.0.0.0_x64__abcd123456789\Editor.exe"
        };
        string? target = null;
        bool accepted = WindowsApplicationLauncher.LaunchOrActivateCustom(profile,
            (path, _) => { target = path; return true; });

        Assert.True(accepted);
        Assert.Equal(@"shell:AppsFolder\Vendor.Editor_abcd123456789!Editor", target);
    }

    [Theory]
    [InlineData("shell:AppsFolder")]
    [InlineData(@"Vendor.App_abcd123456789!Wrong\Path")]
    [InlineData("Vendor.App_abcd123456789!")]
    public void InvalidPackagedApplicationIdIsNotLaunched(string appId)
    {
        var profile = new CustomApplicationProfile { ApplicationUserModelId = appId };
        var failures = new List<string>();
        bool accepted = WindowsApplicationLauncher.LaunchOrActivateCustom(
            profile, (_, _) => throw new InvalidOperationException("Unexpected launch"), failures.Add);

        Assert.False(accepted);
        Assert.Single(failures);
    }

    [Theory]
    [InlineData(true, @"C:\Program Files\Example\Example.exe")]
    [InlineData(true, @"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Example.lnk")]
    [InlineData(true, "https://example.com/")]
    [InlineData(true, "ms-settings:bluetooth")]
    [InlineData(false, @"C:\Program Files\Example\Example.exe")]
    public void ShellTargetUsesOnlyTheLauncherForTheCurrentElevation(bool isElevated, string target)
    {
        var explorerTargets = new List<string>();
        var directTargets = new List<string>();

        bool accepted = WindowsApplicationLauncher.TryOpenShellTarget(
            target, "open test target", () => isElevated, explorerTargets.Add, directTargets.Add);

        Assert.True(accepted);
        Assert.Equal(isElevated ? [target] : Array.Empty<string>(), explorerTargets);
        Assert.Equal(isElevated ? Array.Empty<string>() : [target], directTargets);
    }

    [Fact]
    public void ExplorerFailureDoesNotStartTargetDirectly()
    {
        var directTargets = new List<string>();
        var failures = new List<string>();

        bool accepted = WindowsApplicationLauncher.TryOpenShellTarget(
            "https://example.com/",
            "open test URL",
            () => true,
            _ => throw new InvalidOperationException("Desktop Shell is unavailable."),
            directTargets.Add,
            failures.Add);

        Assert.False(accepted);
        Assert.Empty(directTargets);
        Assert.Equal("Desktop Shell is unavailable.", Assert.Single(failures));
    }

    [Fact]
    public void UnknownElevationDoesNotStartTarget()
    {
        var launchedTargets = new List<string>();

        bool accepted = WindowsApplicationLauncher.TryOpenShellTarget(
            "https://example.com/",
            "open test URL",
            () => throw new InvalidOperationException("Process elevation could not be read."),
            launchedTargets.Add,
            launchedTargets.Add);

        Assert.False(accepted);
        Assert.Empty(launchedTargets);
    }

    [Fact]
    public void CustomApplicationWithArgumentsActivatesRunningWindowInsteadOfRelaunching()
    {
        string tempExe = Path.Combine(Path.GetTempPath(), $"rb-args-activate-{Guid.NewGuid():N}.exe");
        File.WriteAllBytes(tempExe, []);
        try
        {
            var profile = new CustomApplicationProfile { ExecutablePath = tempExe };
            bool launchCalled = false;
            nint activatedHandle = 0;

            bool accepted = WindowsApplicationLauncher.LaunchOrActivateCustom(
                profile,
                "  /id AudioPlaybackDiagnostic  ",
                (_, _, _) => { launchCalled = true; return true; },
                findRunningWindow: (_, _) => 1234,
                activateWindow: hwnd => { activatedHandle = hwnd; return true; });

            Assert.True(accepted);
            Assert.False(launchCalled);
            Assert.Equal((nint)1234, activatedHandle);
        }
        finally
        {
            if (File.Exists(tempExe)) File.Delete(tempExe);
        }
    }

    [Fact]
    public void CustomApplicationWithArgumentsReturnsFalseWithoutRelaunchingWhenActivationFails()
    {
        string tempExe = Path.Combine(Path.GetTempPath(), $"rb-args-activate-fail-{Guid.NewGuid():N}.exe");
        File.WriteAllBytes(tempExe, []);
        try
        {
            var profile = new CustomApplicationProfile { ExecutablePath = tempExe };
            bool launchCalled = false;
            var failures = new List<string>();

            bool accepted = WindowsApplicationLauncher.LaunchOrActivateCustom(
                profile,
                "/id AudioPlaybackDiagnostic",
                (_, _, _) => { launchCalled = true; return true; },
                failures.Add,
                findRunningWindow: (_, _) => 1234,
                activateWindow: _ => false);

            Assert.False(accepted);
            Assert.False(launchCalled);
            Assert.Single(failures);
        }
        finally
        {
            if (File.Exists(tempExe)) File.Delete(tempExe);
        }
    }

    [Fact]
    public void CustomApplicationWithArgumentsForwardsTrimmedArgumentsWhenNotRunning()
    {
        string tempExe = Path.Combine(Path.GetTempPath(), $"rb-args-launch-{Guid.NewGuid():N}.exe");
        File.WriteAllBytes(tempExe, []);
        try
        {
            var profile = new CustomApplicationProfile { ExecutablePath = tempExe };
            string? launchedPath = null;
            string? launchedArgs = null;
            bool activateCalled = false;

            bool accepted = WindowsApplicationLauncher.LaunchOrActivateCustom(
                profile,
                "  /id AudioPlaybackDiagnostic  ",
                (path, args, _) => { launchedPath = path; launchedArgs = args; return true; },
                findRunningWindow: (_, _) => 0,
                activateWindow: _ => { activateCalled = true; return true; });

            Assert.True(accepted);
            Assert.False(activateCalled);
            Assert.Equal(Path.GetFullPath(tempExe), launchedPath);
            Assert.Equal("/id AudioPlaybackDiagnostic", launchedArgs);
        }
        finally
        {
            if (File.Exists(tempExe)) File.Delete(tempExe);
        }
    }

    [Fact]
    public void CustomApplicationWithWhitespaceArgumentsPassesNullArgumentsWhenNotRunning()
    {
        string tempExe = Path.Combine(Path.GetTempPath(), $"rb-noargs-test-{Guid.NewGuid():N}.exe");
        File.WriteAllBytes(tempExe, []);
        try
        {
            var profile = new CustomApplicationProfile { ExecutablePath = tempExe };
            string? launchedPath = null;
            string? launchedArgs = "unexpected";

            bool accepted = WindowsApplicationLauncher.LaunchOrActivateCustom(
                profile,
                "   ",
                (path, args, _) => { launchedPath = path; launchedArgs = args; return true; },
                findRunningWindow: (_, _) => 0,
                activateWindow: _ => true);

            Assert.True(accepted);
            Assert.Equal(Path.GetFullPath(tempExe), launchedPath);
            Assert.Null(launchedArgs);
        }
        finally
        {
            if (File.Exists(tempExe)) File.Delete(tempExe);
        }
    }

    [Fact]
    public void PackagedApplicationIgnoresLaunchArguments()
    {
        var profile = new CustomApplicationProfile
        {
            ApplicationUserModelId = "Vendor.Editor_abcd123456789!Editor",
            ExecutablePath = @"C:\Program Files\WindowsApps\Vendor.Editor_1.0.0.0_x64__abcd123456789\Editor.exe"
        };
        string? launchedPath = null;
        string? launchedArgs = "unexpected";

        bool accepted = WindowsApplicationLauncher.LaunchOrActivateCustom(
            profile,
            "/id AudioPlaybackDiagnostic",
            (path, args, _) => { launchedPath = path; launchedArgs = args; return true; });

        Assert.True(accepted);
        Assert.Equal(@"shell:AppsFolder\Vendor.Editor_abcd123456789!Editor", launchedPath);
        Assert.Null(launchedArgs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ShellTargetWithArgumentsUsesOnlyTheLauncherForCurrentElevation(bool isElevated)
    {
        const string target = @"C:\Windows\System32\msdt.exe";
        const string arguments = "/id AudioPlaybackDiagnostic";
        var explorerCalls = new List<(string Target, string? Arguments)>();
        var directCalls = new List<(string Target, string? Arguments)>();

        bool accepted = WindowsApplicationLauncher.TryOpenShellTarget(
            target,
            arguments,
            "launch test target",
            () => isElevated,
            (file, args) => explorerCalls.Add((file, args)),
            (file, args) => directCalls.Add((file, args)));

        Assert.True(accepted);
        if (isElevated)
        {
            Assert.Equal([(target, arguments)], explorerCalls);
            Assert.Empty(directCalls);
        }
        else
        {
            Assert.Empty(explorerCalls);
            Assert.Equal([(target, arguments)], directCalls);
        }
    }

    [Fact]
    public void ExplorerFailureWithArgumentsDoesNotFallBackToDirectLaunch()
    {
        var directCalls = new List<(string Target, string? Arguments)>();
        var failures = new List<string>();

        bool accepted = WindowsApplicationLauncher.TryOpenShellTarget(
            @"C:\Windows\System32\msdt.exe",
            "/id AudioPlaybackDiagnostic",
            "launch test target",
            () => true,
            (_, _) => throw new InvalidOperationException("Desktop Shell is unavailable."),
            (file, args) => directCalls.Add((file, args)),
            failures.Add);

        Assert.False(accepted);
        Assert.Empty(directCalls);
        Assert.Equal("Desktop Shell is unavailable.", Assert.Single(failures));
    }
}
