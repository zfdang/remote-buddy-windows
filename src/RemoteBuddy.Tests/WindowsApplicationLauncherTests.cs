// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Integrations;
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
                activateWindow: _ => { activateCalled = true; return true; },
                schedulePostLaunchActivation: (_, _) => { });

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
                activateWindow: _ => true,
                schedulePostLaunchActivation: (_, _) => { });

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

    [Fact]
    public void PackagedApplicationActivatesRunningWindowInsteadOfRelaunching()
    {
        var profile = new CustomApplicationProfile
        {
            ApplicationUserModelId = "Vendor.Editor_abcd123456789!Editor"
        };
        bool launchCalled = false;
        bool postLaunchScheduled = false;
        nint activatedHandle = 0;

        bool accepted = WindowsApplicationLauncher.LaunchOrActivateCustom(
            profile,
            arguments: null,
            (_, _, _) => { launchCalled = true; return true; },
            activateWindow: hwnd => { activatedHandle = hwnd; return true; },
            findRunningPackagedWindow: appId => appId == profile.ApplicationUserModelId ? 4321 : 0,
            schedulePostLaunchActivation: (_, _) => postLaunchScheduled = true);

        Assert.True(accepted);
        Assert.False(launchCalled);
        Assert.False(postLaunchScheduled);
        Assert.Equal((nint)4321, activatedHandle);
    }

    [Fact]
    public void PackagedApplicationFallsBackToLaunchAndSchedulesPostLaunchActivationWhenNotRunning()
    {
        var profile = new CustomApplicationProfile
        {
            ApplicationUserModelId = "Vendor.Editor_abcd123456789!Editor"
        };
        string? launchedTarget = null;
        bool postLaunchScheduled = false;

        bool accepted = WindowsApplicationLauncher.LaunchOrActivateCustom(
            profile,
            arguments: null,
            (target, _, _) => { launchedTarget = target; return true; },
            activateWindow: _ => true,
            findRunningPackagedWindow: _ => 0,
            schedulePostLaunchActivation: (_, _) => postLaunchScheduled = true);

        Assert.True(accepted);
        Assert.Equal(@"shell:AppsFolder\Vendor.Editor_abcd123456789!Editor", launchedTarget);
        Assert.True(postLaunchScheduled);
    }

    [Fact]
    public void CustomApplicationSchedulesPostLaunchActivationWhenWindowNotYetVisible()
    {
        string tempExe = Path.Combine(Path.GetTempPath(), $"rb-tray-wake-{Guid.NewGuid():N}.exe");
        File.WriteAllBytes(tempExe, []);
        try
        {
            var profile = new CustomApplicationProfile { ExecutablePath = tempExe };
            int findCount = 0;
            nint activatedHandle = 0;
            bool postLaunchScheduled = false;

            bool accepted = WindowsApplicationLauncher.LaunchOrActivateCustom(
                profile,
                arguments: null,
                (_, _, _) => true,
                findRunningWindow: (_, _) => ++findCount == 1 ? 0 : 9876,
                activateWindow: hwnd => { activatedHandle = hwnd; return true; },
                schedulePostLaunchActivation: (find, activate) =>
                {
                    postLaunchScheduled = true;
                    nint hwnd = find();
                    if (hwnd != 0) activate(hwnd);
                });

            Assert.True(accepted);
            Assert.True(postLaunchScheduled);
            Assert.Equal((nint)9876, activatedHandle);
        }
        finally
        {
            if (File.Exists(tempExe)) File.Delete(tempExe);
        }
    }

    [Fact]
    public void CustomApplicationDoesNotSchedulePostLaunchActivationWhenLaunchFails()
    {
        string tempExe = Path.Combine(Path.GetTempPath(), $"rb-launch-fail-{Guid.NewGuid():N}.exe");
        File.WriteAllBytes(tempExe, []);
        try
        {
            var profile = new CustomApplicationProfile { ExecutablePath = tempExe };
            bool postLaunchScheduled = false;

            bool accepted = WindowsApplicationLauncher.LaunchOrActivateCustom(
                profile,
                arguments: null,
                (_, _, _) => false,
                findRunningWindow: (_, _) => 0,
                activateWindow: _ => true,
                schedulePostLaunchActivation: (_, _) => postLaunchScheduled = true);

            Assert.False(accepted);
            Assert.False(postLaunchScheduled);
        }
        finally
        {
            if (File.Exists(tempExe)) File.Delete(tempExe);
        }
    }

    [Theory]
    [InlineData(@"C:\Apps\Slack\slack.exe", @"C:\Apps\Slack\slack.exe", true)]
    [InlineData(@"C:\Apps\Slack\slack.exe", @"C:\Apps\Slack\app-4.39\slack.exe", true)]
    [InlineData(@"C:\Apps\DingDing\DingtalkLauncher.exe", @"C:\Apps\DingDing\main\current\DingTalk.exe", true)]
    [InlineData(@"C:\Apps\Slack\slack.exe", @"C:\Apps\Slack2\slack.exe", false)]
    [InlineData(@"C:\Apps\Slack\slack.exe", null, false)]
    public void IsSameOrChildDirectoryMatchesLauncherAndNestedExecutable(
        string configuredExecutable,
        string? runningExecutable,
        bool expected)
    {
        Assert.Equal(expected, WindowsApplicationLauncher.IsSameOrChildDirectory(configuredExecutable, runningExecutable));
    }

    [Theory]
    [InlineData(@"C:\Apps\DingDing\DingtalkLauncher.exe", true)]
    [InlineData(@"C:\Program Files\WeChat\WeChat.exe", true)]
    [InlineData(@"C:\Users\alice\AppData\Local\slack\slack.exe", true)]
    [InlineData(@"C:\Windows\System32\notepad.exe", false)]
    [InlineData(@"C:\Windows\explorer.exe", false)]
    [InlineData(@"C:\Program Files\tool.exe", false)]
    [InlineData(@"C:\ProgramData\tool.exe", false)]
    [InlineData(@"C:\Users\alice\Desktop\tool.exe", false)]
    [InlineData(@"C:\Users\alice\Downloads\tool.exe", false)]
    [InlineData(@"C:\Users\alice\AppData\Local\tool.exe", false)]
    [InlineData(@"C:\Users\alice\AppData\Roaming\tool.exe", false)]
    [InlineData(@"C:\Users\alice\AppData\Local\Programs\app.exe", false)]
    [InlineData(@"C:\Users\alice\AppData\Local\Microsoft\WindowsApps\wt.exe", false)]
    [InlineData(@"C:\app.exe", false)]
    public void IsDedicatedAppDirectoryExcludesSharedSystemAndRootFolders(string executablePath, bool expected)
    {
        Assert.Equal(expected, WindowsApplicationLauncher.IsDedicatedAppDirectory(executablePath));
    }

    [Theory]
    [InlineData("Progman", true)]
    [InlineData("WorkerW", true)]
    [InlineData("Shell_TrayWnd", true)]
    [InlineData("Shell_SecondaryTrayWnd", true)]
    [InlineData("NotifyIconOverflowWindow", true)]
    [InlineData("Windows.UI.Core.CoreWindow", true)]
    [InlineData("CabinetWClass", false)]
    [InlineData("ApplicationFrameWindow", false)]
    [InlineData("Chrome_WidgetWin_1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsShellChromeWindowClassExcludesDesktopTaskbarAndCoreWindow(string? className, bool expected)
    {
        Assert.Equal(expected, WindowsApplicationLauncher.IsShellChromeWindowClass(className));
    }

    [Fact]
    public async Task SchedulePostLaunchActivationCancelsPreviousPendingPoll()
    {
        var firstActivated = new TaskCompletionSource<nint>();
        var secondActivated = new TaskCompletionSource<nint>();

        WindowsApplicationLauncher.SchedulePostLaunchActivation(
            () => 1111,
            hwnd => { firstActivated.TrySetResult(hwnd); return true; },
            maxAttempts: 5,
            intervalMs: 10_000);

        WindowsApplicationLauncher.SchedulePostLaunchActivation(
            () => 2222,
            hwnd => { secondActivated.TrySetResult(hwnd); return true; },
            maxAttempts: 5,
            intervalMs: 20);

        nint result = await secondActivated.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal((nint)2222, result);
        Assert.False(firstActivated.Task.IsCompleted);
    }

    [Fact]
    public async Task SchedulePostLaunchActivationRetriesWhenActivationInitiallyReturnsFalse()
    {
        int activationCalls = 0;
        var succeeded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        WindowsApplicationLauncher.SchedulePostLaunchActivation(
            () => 5555,
            _ =>
            {
                int call = Interlocked.Increment(ref activationCalls);
                if (call >= 2)
                {
                    succeeded.TrySetResult(true);
                    return true;
                }
                return false;
            },
            maxAttempts: 5,
            intervalMs: 20);

        await succeeded.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(60);
        Assert.Equal(2, Volatile.Read(ref activationCalls));
    }

    private static IReadOnlyList<AppLaunchTarget> GetChatGptLaunchTargets()
    {
        Assert.True(AppIntegrationCatalog.TryGetById("chatgpt", out var def));
        return def.Launch.GetEffectiveLaunchTargets();
    }

    [Fact]
    public void ChatGptPriority_LaunchesInstalledChatGptEvenWhenCodexIsRunning()
    {
        nint activated = 0;
        string? launched = null;

        bool ok = WindowsApplicationLauncher.LaunchOrActivatePresetTargets(
            PresetApplication.ChatGPT,
            GetChatGptLaunchTargets(),
            findRunningWindow: names => names.Contains("Codex", StringComparer.OrdinalIgnoreCase) ? 200 : 0,
            activateWindow: hwnd => { activated = hwnd; return true; },
            fileExists: path => path.EndsWith("ChatGPT.exe", StringComparison.OrdinalIgnoreCase),
            resolveAppPathRegistry: _ => null,
            enumerateStartMenuShortcuts: () => [],
            openApplicationTarget: (target, _) => { launched = target; return true; },
            schedulePostLaunchActivation: (_, _) => { });

        Assert.True(ok);
        Assert.Equal((nint)0, activated);
        Assert.NotNull(launched);
        Assert.EndsWith("ChatGPT.exe", launched!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ChatGptPriority_ResolvesChatGptFromRegistryBeforeCodexCandidatePath()
    {
        string? launched = null;

        bool ok = WindowsApplicationLauncher.LaunchOrActivatePresetTargets(
            PresetApplication.ChatGPT,
            GetChatGptLaunchTargets(),
            findRunningWindow: _ => 0,
            activateWindow: _ => false,
            fileExists: path => path.EndsWith("Codex.exe", StringComparison.OrdinalIgnoreCase),
            resolveAppPathRegistry: exe => exe.Equals("ChatGPT.exe", StringComparison.OrdinalIgnoreCase)
                ? @"C:\Custom\ChatGPT\ChatGPT.exe"
                : null,
            enumerateStartMenuShortcuts: () => [],
            openApplicationTarget: (target, _) => { launched = target; return true; },
            schedulePostLaunchActivation: (_, _) => { });

        Assert.True(ok);
        Assert.Equal(@"C:\Custom\ChatGPT\ChatGPT.exe", launched);
    }

    [Fact]
    public void ChatGptPriority_PrefersChatGptStartMenuShortcutRegardlessOfEnumerationOrder()
    {
        string? launched = null;

        bool ok = WindowsApplicationLauncher.LaunchOrActivatePresetTargets(
            PresetApplication.ChatGPT,
            GetChatGptLaunchTargets(),
            findRunningWindow: _ => 0,
            activateWindow: _ => false,
            fileExists: _ => false,
            resolveAppPathRegistry: _ => null,
            enumerateStartMenuShortcuts: () => [@"C:\StartMenu\Codex.lnk", @"C:\StartMenu\ChatGPT.lnk"],
            openApplicationTarget: (target, _) => { launched = target; return true; },
            schedulePostLaunchActivation: (_, _) => { });

        Assert.True(ok);
        Assert.Equal(@"C:\StartMenu\ChatGPT.lnk", launched);
    }

    [Fact]
    public void ChatGptPriority_FallsBackToCodexWhenChatGptIsUnavailable()
    {
        nint activated = 0;
        bool activatedOk = WindowsApplicationLauncher.LaunchOrActivatePresetTargets(
            PresetApplication.ChatGPT,
            GetChatGptLaunchTargets(),
            findRunningWindow: names => names.Contains("Codex", StringComparer.OrdinalIgnoreCase) ? 300 : 0,
            activateWindow: hwnd => { activated = hwnd; return true; },
            fileExists: _ => false,
            resolveAppPathRegistry: _ => null,
            enumerateStartMenuShortcuts: () => [],
            openApplicationTarget: (_, _) => throw new InvalidOperationException("Unexpected launch"),
            schedulePostLaunchActivation: (_, _) => { });

        Assert.True(activatedOk);
        Assert.Equal((nint)300, activated);

        string? launched = null;
        bool launchedOk = WindowsApplicationLauncher.LaunchOrActivatePresetTargets(
            PresetApplication.ChatGPT,
            GetChatGptLaunchTargets(),
            findRunningWindow: _ => 0,
            activateWindow: _ => false,
            fileExists: path => path.EndsWith("Codex.exe", StringComparison.OrdinalIgnoreCase),
            resolveAppPathRegistry: _ => null,
            enumerateStartMenuShortcuts: () => [],
            openApplicationTarget: (target, _) => { launched = target; return true; },
            schedulePostLaunchActivation: (_, _) => { });

        Assert.True(launchedOk);
        Assert.NotNull(launched);
        Assert.EndsWith("Codex.exe", launched!, StringComparison.OrdinalIgnoreCase);
    }

    private static AppIntegrationEntry CreateChatGptEntryRecordedForCodex()
    {
        var config = new AppConfig();
        string entryId = AppIntegrationEntry.CatalogId("chatgpt");
        Assert.True(AppIntegrationPolicy.SaveRecordedCustomFocusTarget(
            config,
            entryId,
            new CustomIntegrationInputTarget
            {
                Kind = CustomIntegrationTargetKind.WindowCoordinate,
                TargetProcessName = "Codex",
                Coordinate = new CustomIntegrationCoordinateTarget
                {
                    HorizontalRatio = 0.5,
                    VerticalRatio = 0.9,
                    BottomInset = 40
                }
            }));
        var entry = AppIntegrationPolicy.FindEntryById(config, entryId);
        Assert.NotNull(entry);
        return entry!;
    }

    [Fact]
    public void RecordedCodexTarget_StrictLaunchFailsWhenCodexIsUninstalledEvenIfChatGptExists()
    {
        var entry = CreateChatGptEntryRecordedForCodex();
        var targets = WindowsApplicationLauncher.ResolveIntegrationEntryLaunchTargets(entry, strictRecordedTarget: true);
        string? launched = null;
        var failures = new List<string>();

        bool ok = WindowsApplicationLauncher.LaunchOrActivatePresetTargets(
            PresetApplication.ChatGPT,
            targets,
            findRunningWindow: _ => 0,
            activateWindow: _ => false,
            fileExists: path => path.EndsWith("ChatGPT.exe", StringComparison.OrdinalIgnoreCase),
            resolveAppPathRegistry: _ => null,
            enumerateStartMenuShortcuts: () => [],
            openApplicationTarget: (target, _) => { launched = target; return true; },
            schedulePostLaunchActivation: (_, _) => { },
            showFailure: failures.Add);

        Assert.False(ok);
        Assert.Null(launched);
        Assert.Single(failures);
    }

    [Fact]
    public void RecordedCodexTarget_ReRecordFallsBackToChatGptWhenCodexIsUninstalled()
    {
        var entry = CreateChatGptEntryRecordedForCodex();
        var targets = WindowsApplicationLauncher.ResolveIntegrationEntryLaunchTargets(entry, strictRecordedTarget: false);
        string? launched = null;

        bool ok = WindowsApplicationLauncher.LaunchOrActivatePresetTargets(
            PresetApplication.ChatGPT,
            targets,
            findRunningWindow: _ => 0,
            activateWindow: _ => false,
            fileExists: path => path.EndsWith("ChatGPT.exe", StringComparison.OrdinalIgnoreCase),
            resolveAppPathRegistry: _ => null,
            enumerateStartMenuShortcuts: () => [],
            openApplicationTarget: (target, _) => { launched = target; return true; },
            schedulePostLaunchActivation: (_, _) => { });

        Assert.True(ok);
        Assert.NotNull(launched);
        Assert.EndsWith("ChatGPT.exe", launched!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RecordedCodexTarget_ReRecordPrefersCodexWhenBothAreInstalled()
    {
        var entry = CreateChatGptEntryRecordedForCodex();
        var targets = WindowsApplicationLauncher.ResolveIntegrationEntryLaunchTargets(entry, strictRecordedTarget: false);
        string? launched = null;

        bool ok = WindowsApplicationLauncher.LaunchOrActivatePresetTargets(
            PresetApplication.ChatGPT,
            targets,
            findRunningWindow: _ => 0,
            activateWindow: _ => false,
            fileExists: path => path.EndsWith("Codex.exe", StringComparison.OrdinalIgnoreCase) ||
                                path.EndsWith("ChatGPT.exe", StringComparison.OrdinalIgnoreCase),
            resolveAppPathRegistry: _ => null,
            enumerateStartMenuShortcuts: () => [],
            openApplicationTarget: (target, _) => { launched = target; return true; },
            schedulePostLaunchActivation: (_, _) => { });

        Assert.True(ok);
        Assert.NotNull(launched);
        Assert.EndsWith("Codex.exe", launched!, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false, (uint)ExplorerShellLauncher.TokenElevationType.Default, false)]
    [InlineData(false, (uint)ExplorerShellLauncher.TokenElevationType.Limited, false)]
    [InlineData(true, (uint)ExplorerShellLauncher.TokenElevationType.Default, false)]
    [InlineData(true, (uint)ExplorerShellLauncher.TokenElevationType.Full, true)]
    [InlineData(true, 99u, true)]
    public void DesktopShellSplitTokenElevationCheckMatchesExpectedBehavior(
        bool isElevated,
        uint elevationType,
        bool expected)
    {
        var state = new ExplorerShellLauncher.TokenElevationState(
            isElevated,
            (ExplorerShellLauncher.TokenElevationType)elevationType);
        Assert.Equal(expected, ExplorerShellLauncher.IsDesktopShellSplitTokenElevated(state));
    }

    [Fact]
    public void ResolveStandaloneTarget_PrefersCandidateThenRegistryThenStartMenu()
    {
        var target = new RemoteBuddy.Core.Integrations.AppLaunchTarget(
            ProcessNames: ["Typeless"],
            ExecutableNames: ["Typeless.exe"],
            CandidatePaths: [@"C:\Apps\Typeless\Typeless.exe"],
            StartMenuKeywords: ["Typeless"]);

        string? candidate = WindowsApplicationLauncher.ResolveStandaloneTarget(
            target,
            fileExists: path => string.Equals(path, @"C:\Apps\Typeless\Typeless.exe", StringComparison.OrdinalIgnoreCase),
            resolveAppPathRegistry: _ => @"C:\Registry\Typeless.exe",
            enumerateStartMenuShortcuts: () => [@"C:\Start\Typeless.lnk"]);
        Assert.Equal(@"C:\Apps\Typeless\Typeless.exe", candidate);

        string? registry = WindowsApplicationLauncher.ResolveStandaloneTarget(
            target,
            fileExists: _ => false,
            resolveAppPathRegistry: exe => exe == "Typeless.exe" ? @"C:\Registry\Typeless.exe" : null,
            enumerateStartMenuShortcuts: () => [@"C:\Start\Typeless.lnk"]);
        Assert.Equal(@"C:\Registry\Typeless.exe", registry);

        string? shortcut = WindowsApplicationLauncher.ResolveStandaloneTarget(
            target,
            fileExists: _ => false,
            resolveAppPathRegistry: _ => null,
            enumerateStartMenuShortcuts: () => [@"C:\Start\Other.lnk", @"C:\Start\Typeless.lnk"]);
        Assert.Equal(@"C:\Start\Typeless.lnk", shortcut);

        string? missing = WindowsApplicationLauncher.ResolveStandaloneTarget(
            target,
            fileExists: _ => false,
            resolveAppPathRegistry: _ => null,
            enumerateStartMenuShortcuts: () => []);
        Assert.Null(missing);
    }

    [Fact]
    public void TryOpenBackgroundTarget_RoutesNoActivateAndCapturesErrors()
    {
        var explorerCalls = new List<(string Target, int Show)>();
        var directCalls = new List<(string Target, int Show)>();

        bool okElevated = WindowsApplicationLauncher.TryOpenBackgroundTarget(
            @"C:\Apps\Typeless.exe",
            isElevated: () => true,
            openViaExplorer: (file, show) => explorerCalls.Add((file, show)),
            openDirectly: (file, show) => directCalls.Add((file, show)),
            out var elevatedError);
        Assert.True(okElevated);
        Assert.Null(elevatedError);
        Assert.Equal([(@"C:\Apps\Typeless.exe", ExplorerShellLauncher.ShowNoActivate)], explorerCalls);
        Assert.Empty(directCalls);

        explorerCalls.Clear();
        bool okStandard = WindowsApplicationLauncher.TryOpenBackgroundTarget(
            @"C:\Apps\Typeless.exe",
            isElevated: () => false,
            openViaExplorer: (file, show) => explorerCalls.Add((file, show)),
            openDirectly: (file, show) => directCalls.Add((file, show)),
            out var standardError);
        Assert.True(okStandard);
        Assert.Null(standardError);
        Assert.Empty(explorerCalls);
        Assert.Equal([(@"C:\Apps\Typeless.exe", ExplorerShellLauncher.ShowNoActivate)], directCalls);

        bool failed = WindowsApplicationLauncher.TryOpenBackgroundTarget(
            @"C:\Apps\Missing.exe",
            isElevated: () => false,
            openViaExplorer: (_, _) => { },
            openDirectly: (_, _) => throw new InvalidOperationException("boom"),
            out var failureError);
        Assert.False(failed);
        Assert.IsType<InvalidOperationException>(failureError);
    }
}
