// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Integrations;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public class CustomApplicationIntegrationTests
{
    private sealed class FakeCaptureService(Func<CustomApplicationIntegration, CancellationToken, Task<CustomIntegrationCaptureResult>> handler)
        : ICustomIntegrationCaptureService
    {
        public Task<CustomIntegrationCaptureResult> CaptureAsync(CustomApplicationIntegration app, CancellationToken ct) =>
            handler(app, ct);
    }

    private static string CreateTempConfigPath() =>
        Path.Combine(Path.GetTempPath(), $"rb-custom-appint-{Guid.NewGuid():N}.json");

    private static void CleanupConfigPath(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
    }

    [Fact]
    public void NormalizedAccessibilityFrame_ComputesClampedBoundsAndManhattanDistance()
    {
        var frame = NormalizedAccessibilityFrame.TryFromBounds(
            elemLeft: 200, elemTop: 700, elemRight: 800, elemBottom: 800,
            winLeft: 100, winTop: 100, winRight: 1100, winBottom: 900);

        Assert.NotNull(frame);
        Assert.Equal(0.1, frame!.X, 3);
        Assert.Equal(0.75, frame.Y, 3);
        Assert.Equal(0.6, frame.Width, 3);
        Assert.Equal(0.125, frame.Height, 3);

        var shifted = new NormalizedAccessibilityFrame(0.15, 0.75, 0.6, 0.125);
        Assert.Equal(0.05, frame.ManhattanDistance(shifted), 4);

        // Invalid dimensions return null
        Assert.Null(NormalizedAccessibilityFrame.TryFromBounds(10, 10, 10, 20, 0, 0, 100, 100));
        Assert.Null(NormalizedAccessibilityFrame.TryFromBounds(10, 10, 20, 20, 0, 0, 0, 100));
    }

    [Fact]
    public void CoordinateTarget_PreservesBottomInsetForLowerHalfComposersAndRejectsTinyWindows()
    {
        // Window 1000x800 at (100, 50) -> bottom = 850. Click at (500, 790) -> vRatio = 0.925, bottomInset = 60.
        var target = CustomIntegrationCoordinateTarget.FromClick(
            clickX: 500, clickY: 790,
            winLeft: 100, winTop: 50, winRight: 1100, winBottom: 850);

        Assert.NotNull(target);
        Assert.Equal(0.4, target!.HorizontalRatio, 3);
        Assert.Equal(0.925, target.VerticalRatio, 3);
        Assert.Equal(60.0, target.BottomInset, 3);

        // Resize window taller (1000x1200 at 0,0): bottomInset=60 keeps point near bottom (1200 - 60 = 1140).
        Assert.True(target.TryComputeFocusPoint(0, 0, 1000, 1200, out int x, out int y));
        Assert.Equal(400, x);
        Assert.Equal(1140, y);

        // Too small window rejected
        Assert.False(target.TryComputeFocusPoint(0, 0, 100, 100, out _, out _));
    }

    [Fact]
    public void UiaMatcher_ScoresSemanticMatchAndRejectsSensitiveOrAmbiguousCandidates()
    {
        var target = new CustomIntegrationUiaTarget
        {
            ControlType = CustomIntegrationUiaMatcher.ControlTypeEdit,
            AutomationId = "composer-input",
            Name = "Message input",
            HelpText = "Type a message",
            AriaRole = "textbox",
            Context = "chat footer composer",
            AncestorControlTypes = [50026, 50033],
            NormalizedFrame = new NormalizedAccessibilityFrame(0.2, 0.85, 0.6, 0.08)
        };

        var exactCandidate = new CustomIntegrationUiaCandidate(
            ControlType: CustomIntegrationUiaMatcher.ControlTypeEdit,
            LocalizedControlType: "edit",
            AutomationId: "composer-input",
            Name: "Message input",
            HelpText: "Type a message",
            ClassName: "RichEditD2DPT",
            AriaRole: "textbox",
            Context: "chat footer composer",
            AncestorControlTypes: [50026, 50033],
            NormalizedFrame: new NormalizedAccessibilityFrame(0.21, 0.84, 0.59, 0.08),
            IsEnabled: true,
            IsOffscreen: false,
            IsPassword: false);

        var wrongAutoIdCandidate = exactCandidate with { AutomationId = "search-box" };
        var passwordCandidate = exactCandidate with { IsPassword = true };
        var sensitiveNameCandidate = exactCandidate with { AutomationId = null, Name = "Enter password" };

        Assert.True(CustomIntegrationUiaMatcher.PassesCachedPreFilter(
            target, exactCandidate.ControlType, exactCandidate.AutomationId, exactCandidate.Name,
            exactCandidate.HelpText, exactCandidate.ClassName, exactCandidate.AriaRole,
            exactCandidate.NormalizedFrame, exactCandidate.IsEnabled, exactCandidate.IsOffscreen, exactCandidate.IsPassword));
        Assert.False(CustomIntegrationUiaMatcher.PassesCachedPreFilter(
            target, wrongAutoIdCandidate.ControlType, wrongAutoIdCandidate.AutomationId, wrongAutoIdCandidate.Name,
            wrongAutoIdCandidate.HelpText, wrongAutoIdCandidate.ClassName, wrongAutoIdCandidate.AriaRole,
            wrongAutoIdCandidate.NormalizedFrame, wrongAutoIdCandidate.IsEnabled, wrongAutoIdCandidate.IsOffscreen, wrongAutoIdCandidate.IsPassword));
        Assert.False(CustomIntegrationUiaMatcher.PassesCachedPreFilter(
            target, passwordCandidate.ControlType, passwordCandidate.AutomationId, passwordCandidate.Name,
            passwordCandidate.HelpText, passwordCandidate.ClassName, passwordCandidate.AriaRole,
            passwordCandidate.NormalizedFrame, passwordCandidate.IsEnabled, passwordCandidate.IsOffscreen, passwordCandidate.IsPassword));

        Assert.NotNull(CustomIntegrationUiaMatcher.ScoreCandidate(target, exactCandidate));
        Assert.Null(CustomIntegrationUiaMatcher.ScoreCandidate(target, wrongAutoIdCandidate));
        Assert.Null(CustomIntegrationUiaMatcher.ScoreCandidate(target, passwordCandidate));
        Assert.Null(CustomIntegrationUiaMatcher.ScoreCandidate(target, sensitiveNameCandidate));

        int idx = CustomIntegrationUiaMatcher.SelectBestCandidateIndex(
            target,
            [wrongAutoIdCandidate, exactCandidate],
            out int score);
        Assert.Equal(1, idx);
        Assert.True(score >= CustomIntegrationUiaMatcher.SemanticMatchThreshold);

        // Ambiguous ties must be rejected
        int ambiguousIdx = CustomIntegrationUiaMatcher.SelectBestCandidateIndex(
            target,
            [exactCandidate, exactCandidate],
            out int ambiguousScore);
        Assert.Equal(-1, ambiguousIdx);
        Assert.Equal(-1, ambiguousScore);
    }

    [Fact]
    public void UiaMatcher_FrameOnlyFallbackMatchesCloseGeometryAndRejectsExcludedSearch()
    {
        var frameOnlyTarget = new CustomIntegrationUiaTarget
        {
            ControlType = CustomIntegrationUiaMatcher.ControlTypeDocument,
            NormalizedFrame = new NormalizedAccessibilityFrame(0.2, 0.82, 0.7, 0.12),
            AncestorControlTypes = [50026]
        };
        Assert.False(frameOnlyTarget.HasOwnSemanticFingerprint);

        var closeCandidate = new CustomIntegrationUiaCandidate(
            ControlType: CustomIntegrationUiaMatcher.ControlTypeDocument,
            LocalizedControlType: "document",
            AutomationId: null,
            Name: null,
            HelpText: null,
            ClassName: null,
            AriaRole: null,
            Context: null,
            AncestorControlTypes: [50026],
            NormalizedFrame: new NormalizedAccessibilityFrame(0.21, 0.83, 0.69, 0.12),
            IsEnabled: true,
            IsOffscreen: false,
            IsPassword: false);

        var farCandidate = closeCandidate with
        {
            NormalizedFrame = new NormalizedAccessibilityFrame(0.05, 0.10, 0.2, 0.05)
        };
        var searchCandidate = closeCandidate with { Name = "Search chats" };

        Assert.NotNull(CustomIntegrationUiaMatcher.ScoreCandidate(frameOnlyTarget, closeCandidate));
        Assert.Null(CustomIntegrationUiaMatcher.ScoreCandidate(frameOnlyTarget, farCandidate));
        Assert.Null(CustomIntegrationUiaMatcher.ScoreCandidate(frameOnlyTarget, searchCandidate));
    }

    [Fact]
    public void Policy_EnforcesBuiltInRuleOnlyWhenBuiltInIsEnabled()
    {
        var builtInsDisabled = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["wechat"] = false,
            ["claude"] = false
        };
        var wechatEnabled = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["wechat"] = true,
            ["claude"] = false
        };

        // Disabled built-in does NOT block custom integration
        Assert.False(CustomApplicationIntegrationPolicy.IsBlockedByEnabledBuiltIn(
            "WeChat.exe", @"C:\Program Files\Tencent\WeChat\WeChat.exe", builtInsDisabled, out var none));
        Assert.Null(none);

        // Enabled built-in DOES block custom integration
        Assert.True(CustomApplicationIntegrationPolicy.IsBlockedByEnabledBuiltIn(
            "WeChat.exe", @"C:\Program Files\Tencent\WeChat\WeChat.exe", wechatEnabled, out var blocking));
        Assert.NotNull(blocking);
        Assert.Equal("wechat", blocking!.Id);

        // Unrelated app is never blocked
        Assert.False(CustomApplicationIntegrationPolicy.IsBlockedByEnabledBuiltIn(
            "Slack.exe", @"C:\Apps\Slack\Slack.exe", wechatEnabled, out _));
    }

    [Fact]
    public void Policy_SanitizeDropsSelfDuplicatesAndDisablesUntargetedItems()
    {
        var validTarget = new CustomIntegrationInputTarget
        {
            Kind = CustomIntegrationTargetKind.WindowCoordinate,
            Coordinate = new CustomIntegrationCoordinateTarget { HorizontalRatio = 0.5, VerticalRatio = 0.9 }
        };

        var sanitized = CustomApplicationIntegrationPolicy.Sanitize(
        [
            new CustomApplicationIntegration
            {
                DisplayName = "Remote Buddy",
                ProcessName = "RemoteBuddy.App.exe",
                IsEnabled = true,
                Target = validTarget
            },
            new CustomApplicationIntegration
            {
                DisplayName = "Slack",
                ProcessName = "slack.exe",
                ExecutablePath = @"C:\Users\User\AppData\Local\slack\app-1\slack.exe",
                IsEnabled = true,
                Target = null // No target -> must be forced disabled
            },
            new CustomApplicationIntegration
            {
                DisplayName = "Slack Duplicate",
                ProcessName = "SLACK",
                ExecutablePath = @"C:\Users\User\AppData\Local\slack\app-2\slack.exe",
                IsEnabled = true,
                Target = validTarget
            },
            new CustomApplicationIntegration
            {
                DisplayName = "Notion",
                ProcessName = "Notion.exe",
                IsEnabled = true,
                Target = validTarget
            }
        ]);

        Assert.Equal(2, sanitized.Count);
        Assert.Equal("Slack", sanitized[0].DisplayName);
        Assert.Equal("slack", sanitized[0].ProcessName);
        Assert.False(sanitized[0].IsEnabled);

        Assert.Equal("Notion", sanitized[1].DisplayName);
        Assert.Equal("Notion", sanitized[1].ProcessName);
        Assert.True(sanitized[1].IsEnabled);
        Assert.True(sanitized[1].IsActive);

        // When built-in WeChat is enabled, Sanitize must force conflicting custom WeChat disabled.
        var sanitizedWithBuiltIn = CustomApplicationIntegrationPolicy.Sanitize(
            [
                new CustomApplicationIntegration
                {
                    DisplayName = "WeChat Custom",
                    ProcessName = "WeChat.exe",
                    IsEnabled = true,
                    Target = validTarget
                },
                new CustomApplicationIntegration
                {
                    DisplayName = "Notion",
                    ProcessName = "Notion.exe",
                    IsEnabled = true,
                    Target = validTarget
                }
            ],
            new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { ["wechat"] = true });

        Assert.Equal(2, sanitizedWithBuiltIn.Count);
        Assert.False(sanitizedWithBuiltIn[0].IsEnabled);
        Assert.True(sanitizedWithBuiltIn[1].IsEnabled);
    }

    [Fact]
    public void FocusCustomByCoordinateCore_HandlesNonUiaSurfaceFallbackAndSafetyGuards()
    {
        var coordTarget = new CustomIntegrationCoordinateTarget
        {
            HorizontalRatio = 0.5,
            VerticalRatio = 0.9,
            BottomInset = 40,
            MinimumWindowWidth = 200,
            MinimumWindowHeight = 200
        };
        var elapsed = System.Diagnostics.Stopwatch.StartNew();

        // 1. Explicit WindowCoordinate target on non-UIA surface succeeds when target stays foreground
        int clicks = 0;
        var nonUiaResult = AppComposerFocus.FocusCustomByCoordinateCore(
            "CanvasApp",
            coordTarget,
            checkTarget: () => null,
            elapsed,
            isFallback: false,
            tryGetWindowRect: () => (0, 0, 1000, 800),
            isPointInTargetWindow: (_, _) => true,
            isClickPointPermitted: (_, _) => true,
            sendClick: (_, _) => { clicks++; return true; },
            hasEditableFocus: () => false,
            isTargetForeground: () => true,
            sleepMs: _ => { });
        Assert.Equal(AppFocusResult.ComposerFocused, nonUiaResult);
        Assert.Equal(1, clicks);

        // 2. Explicit WindowCoordinate target fails if window is no longer foreground after click
        var lostForegroundResult = AppComposerFocus.FocusCustomByCoordinateCore(
            "CanvasApp",
            coordTarget,
            checkTarget: () => null,
            elapsed,
            isFallback: false,
            tryGetWindowRect: () => (0, 0, 1000, 800),
            isPointInTargetWindow: (_, _) => true,
            isClickPointPermitted: (_, _) => true,
            sendClick: (_, _) => true,
            hasEditableFocus: () => false,
            isTargetForeground: () => false,
            sleepMs: _ => { });
        Assert.Equal(AppFocusResult.ComposerUnavailable, lostForegroundResult);

        // 3. Fallback coordinate target requires confirmed editable focus
        var unconfirmedFallback = AppComposerFocus.FocusCustomByCoordinateCore(
            "UiaApp",
            coordTarget,
            checkTarget: () => null,
            elapsed,
            isFallback: true,
            tryGetWindowRect: () => (0, 0, 1000, 800),
            isPointInTargetWindow: (_, _) => true,
            isClickPointPermitted: (_, _) => true,
            sendClick: (_, _) => true,
            hasEditableFocus: () => false,
            isTargetForeground: () => true,
            sleepMs: _ => { });
        Assert.Equal(AppFocusResult.ComposerUnavailable, unconfirmedFallback);

        var confirmedFallback = AppComposerFocus.FocusCustomByCoordinateCore(
            "UiaApp",
            coordTarget,
            checkTarget: () => null,
            elapsed,
            isFallback: true,
            tryGetWindowRect: () => (0, 0, 1000, 800),
            isPointInTargetWindow: (_, _) => true,
            isClickPointPermitted: (_, _) => true,
            sendClick: (_, _) => true,
            hasEditableFocus: () => true,
            isTargetForeground: () => true,
            sleepMs: _ => { });
        Assert.Equal(AppFocusResult.ComposerFocused, confirmedFallback);

        // 4. Sensitive field or occluded window blocks click completely
        int blockedClicks = 0;
        var sensitiveBlocked = AppComposerFocus.FocusCustomByCoordinateCore(
            "CanvasApp",
            coordTarget,
            checkTarget: () => null,
            elapsed,
            isFallback: false,
            tryGetWindowRect: () => (0, 0, 1000, 800),
            isPointInTargetWindow: (_, _) => true,
            isClickPointPermitted: (_, _) => false,
            sendClick: (_, _) => { blockedClicks++; return true; },
            hasEditableFocus: () => true,
            isTargetForeground: () => true,
            sleepMs: _ => { });
        Assert.Equal(AppFocusResult.ComposerUnavailable, sensitiveBlocked);
        Assert.Equal(0, blockedClicks);

        var occludedBlocked = AppComposerFocus.FocusCustomByCoordinateCore(
            "CanvasApp",
            coordTarget,
            checkTarget: () => null,
            elapsed,
            isFallback: false,
            tryGetWindowRect: () => (0, 0, 1000, 800),
            isPointInTargetWindow: (_, _) => false,
            isClickPointPermitted: (_, _) => true,
            sendClick: (_, _) => { blockedClicks++; return true; },
            hasEditableFocus: () => true,
            isTargetForeground: () => true,
            sleepMs: _ => { });
        Assert.Equal(AppFocusResult.ComposerUnavailable, occludedBlocked);
        Assert.Equal(0, blockedClicks);
    }

    [Fact]
    public void ConfigService_RoundTripsCustomAppIntegrations()
    {
        string path = CreateTempConfigPath();
        try
        {
            var service = new ConfigService(path);
            service.Update(cfg =>
            {
                cfg.CustomAppIntegrations =
                [
                    new CustomApplicationIntegration
                    {
                        Id = "custom-slack",
                        DisplayName = "Slack",
                        ProcessName = "slack",
                        ExecutablePath = @"C:\Apps\Slack\slack.exe",
                        IsEnabled = true,
                        Target = new CustomIntegrationInputTarget
                        {
                            Kind = CustomIntegrationTargetKind.UiAutomation,
                            UiAutomation = new CustomIntegrationUiaTarget
                            {
                                ControlType = CustomIntegrationUiaMatcher.ControlTypeEdit,
                                AutomationId = "msg_input",
                                Name = "Message #general",
                                NormalizedFrame = new NormalizedAccessibilityFrame(0.25, 0.88, 0.70, 0.08)
                            }
                        }
                    }
                ];
            });

            var reloaded = new ConfigService(path);
            Assert.Single(reloaded.Current.CustomAppIntegrations);
            var item = reloaded.Current.CustomAppIntegrations[0];
            Assert.Equal("custom-slack", item.Id);
            Assert.Equal("Slack", item.DisplayName);
            Assert.Equal("slack", item.ProcessName);
            Assert.True(item.IsActive);
            Assert.Equal(CustomIntegrationTargetKind.UiAutomation, item.Target!.Kind);
            Assert.Equal("msg_input", item.Target.UiAutomation!.AutomationId);
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }

    [Fact]
    public async Task ViewModel_AddRecordToggleAndMutualExclusivityWorkflow()
    {
        string path = CreateTempConfigPath();
        try
        {
            var config = new ConfigService(path);
            CustomIntegrationCaptureResult nextCaptureResult = new(
                CustomIntegrationCaptureStatus.SuccessUiAutomation,
                new CustomIntegrationInputTarget
                {
                    Kind = CustomIntegrationTargetKind.UiAutomation,
                    UiAutomation = new CustomIntegrationUiaTarget
                    {
                        ControlType = CustomIntegrationUiaMatcher.ControlTypeEdit,
                        AutomationId = "chat-input",
                        Name = "Chat Input"
                    }
                });
            AppFocusResult nextTestResult = AppFocusResult.ComposerFocused;

            using var vm = new AppIntegrationViewModel(
                config,
                new FakeCaptureService((_, _) => Task.FromResult(nextCaptureResult)),
                (_, _) => Task.FromResult(nextTestResult));

            // 1. Adding RemoteBuddy itself is rejected
            Assert.False(vm.AddCustomApp("Remote Buddy", "RemoteBuddy.App", @"C:\RB\RemoteBuddy.App.exe"));
            Assert.Equal(AppIntegrationNoticeTone.Warning, vm.NoticeTone);

            // 2. Built-in WeChat is disabled by default -> adding custom WeChat is allowed
            Assert.True(vm.AddCustomApp("WeChat Custom", "WeChat", @"C:\WeChat\WeChat.exe"));
            Assert.Single(vm.CustomApplications);
            var customWeChat = vm.CustomApplications[0];
            Assert.False(customWeChat.HasTarget);
            Assert.False(customWeChat.IsEnabled);

            // 3. Duplicate add is rejected
            Assert.False(vm.AddCustomApp("WeChat Custom 2", "WeChat.exe", @"C:\WeChat\WeChat.exe"));

            // 4. Cannot enable before recording a target
            customWeChat.IsEnabled = true;
            Assert.False(customWeChat.IsEnabled);
            Assert.Equal(AppIntegrationNoticeTone.Warning, vm.NoticeTone);

            // 5. Record UIA target -> auto-enables and persists
            await vm.RecordCustomIntegrationAsync(customWeChat);
            Assert.True(customWeChat.HasTarget);
            Assert.True(customWeChat.IsEnabled);
            Assert.Equal(AppIntegrationNoticeTone.Success, vm.NoticeTone);
            Assert.True(config.Current.CustomAppIntegrations[0].IsActive);

            // 6. Test focus reports success
            await vm.TestCustomIntegrationAsync(customWeChat);
            Assert.True(customWeChat.HasTestStatus);
            Assert.Equal(AppLocalization.Get("AppInt_Test_Success"), customWeChat.TestStatusText);

            // 7. Turning built-in WeChat ON automatically disables custom WeChat
            var builtInWeChat = vm.Applications.First(a => a.Id == "wechat");
            builtInWeChat.IsEnabled = true;
            Assert.False(customWeChat.IsEnabled);
            Assert.False(config.Current.CustomAppIntegrations[0].IsEnabled);

            // 8. While built-in WeChat is ON, re-enabling custom WeChat is blocked
            customWeChat.IsEnabled = true;
            Assert.False(customWeChat.IsEnabled);
            Assert.Equal(AppIntegrationNoticeTone.Warning, vm.NoticeTone);

            // 9. Turning built-in WeChat OFF allows re-enabling custom WeChat
            builtInWeChat.IsEnabled = false;
            customWeChat.IsEnabled = true;
            Assert.True(customWeChat.IsEnabled);

            // 10. EnableAll turns on built-in WeChat and auto-disables custom WeChat
            vm.EnableAllCommand.Execute(null);
            Assert.True(builtInWeChat.IsEnabled);
            Assert.False(customWeChat.IsEnabled);

            // 11. While built-in Claude is ON, adding custom Claude is blocked
            Assert.False(vm.AddCustomApp("Claude Custom", "claude", @"C:\Claude\claude.exe"));
            Assert.Equal(AppIntegrationNoticeTone.Warning, vm.NoticeTone);

            // 12. Remove custom app removes and persists
            vm.RemoveCustomIntegration(customWeChat);
            Assert.Empty(vm.CustomApplications);
            Assert.Empty(config.Current.CustomAppIntegrations);
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }

    [Fact]
    public async Task ViewModel_HandlesSensitiveFieldAndCoordinateCaptureResults()
    {
        string path = CreateTempConfigPath();
        try
        {
            var config = new ConfigService(path);
            CustomIntegrationCaptureResult nextCapture = new(CustomIntegrationCaptureStatus.SensitiveFieldBlocked);

            using var vm = new AppIntegrationViewModel(
                config,
                new FakeCaptureService((_, _) => Task.FromResult(nextCapture)),
                (_, _) => Task.FromResult(AppFocusResult.ComposerUnavailable));

            Assert.True(vm.AddCustomApp("Slack", "slack", @"C:\Slack\slack.exe"));
            var item = vm.CustomApplications[0];

            // Sensitive field blocked -> stays unrecorded & disabled
            await vm.RecordCustomIntegrationAsync(item);
            Assert.False(item.HasTarget);
            Assert.False(item.IsEnabled);
            Assert.Equal(AppIntegrationNoticeTone.Warning, vm.NoticeTone);

            // Coordinate fallback capture succeeds and enables
            nextCapture = new CustomIntegrationCaptureResult(
                CustomIntegrationCaptureStatus.SuccessWindowCoordinate,
                new CustomIntegrationInputTarget
                {
                    Kind = CustomIntegrationTargetKind.WindowCoordinate,
                    Coordinate = new CustomIntegrationCoordinateTarget
                    {
                        HorizontalRatio = 0.5,
                        VerticalRatio = 0.9,
                        BottomInset = 48
                    }
                });

            await vm.RecordCustomIntegrationAsync(item);
            Assert.True(item.HasTarget);
            Assert.True(item.IsEnabled);
            Assert.Equal(CustomIntegrationTargetKind.WindowCoordinate, item.Model.Target!.Kind);

            // Test focus failure sets failure message
            await vm.TestCustomIntegrationAsync(item);
            Assert.Equal(AppLocalization.Get("AppInt_Test_Failed"), item.TestStatusText);
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }

    [Fact]
    public void CustomAppIntegration_LocalizationKeysExistInBothLanguages()
    {
        string[] keys =
        [
            "AppInt_CaptureOverlay_Title",
            "AppInt_CaptureOverlay_Subtitle",
            "AppInt_Custom_SectionTitle",
            "AppInt_Custom_AddAppBtn",
            "AppInt_Custom_BrowseExe",
            "AppInt_Custom_InstalledHeader",
            "AppInt_Custom_NoInstalledApps",
            "AppInt_Custom_Badge",
            "AppInt_Custom_Badge_Uia",
            "AppInt_Custom_Badge_Coord",
            "AppInt_Custom_Badge_Unrecorded",
            "AppInt_Custom_Desc_Unrecorded",
            "AppInt_Custom_Desc_Uia",
            "AppInt_Custom_Desc_Coord",
            "AppInt_Custom_RecordBtn",
            "AppInt_Custom_RerecordBtn",
            "AppInt_Custom_RecordingBtn",
            "AppInt_Custom_TestBtn",
            "AppInt_Custom_Testing",
            "AppInt_Custom_DeleteBtn",
            "AppInt_Custom_DeleteConfirm_Title",
            "AppInt_Custom_DeleteConfirm_Message",
            "AppInt_Custom_EmptyHint",
            "AppInt_Test_Success",
            "AppInt_Test_WindowNotActive",
            "AppInt_Test_TimedOut",
            "AppInt_Test_Failed",
            "AppInt_Notice_InvalidApp",
            "AppInt_Notice_CannotAddSelf",
            "AppInt_Notice_BuiltInEnabled",
            "AppInt_Notice_AlreadyAdded",
            "AppInt_Notice_AddedPromptRecord",
            "AppInt_Notice_RecordBeforeEnable",
            "AppInt_Notice_CustomDisabledByBuiltIn",
            "AppInt_Notice_RecordSuccessUia",
            "AppInt_Notice_RecordSuccessCoord",
            "AppInt_Notice_SensitiveBlocked",
            "AppInt_Notice_LaunchFailed",
            "AppInt_Notice_RecordTimeout",
            "AppInt_Notice_RecordCancelled"
        ];

        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            foreach (string lang in new[] { AppLocalization.ChineseCode, AppLocalization.EnglishCode })
            {
                AppLocalization.SetLanguage(lang);
                foreach (string key in keys)
                {
                    string value = AppLocalization.Get(key);
                    Assert.False(string.IsNullOrWhiteSpace(value), $"Missing key '{key}' in {lang}");
                    Assert.NotEqual(key, value);
                }
            }
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public void CustomApplicationIntegration_PfnMismatchOverridesProcessNameAndRejectsNonFiniteGeometry()
    {
        var app = new CustomApplicationIntegration
        {
            Id = "store-app",
            DisplayName = "Store App A",
            ProcessName = "ApplicationFrameHost",
            PackageFamilyName = "Vendor.AppA_12345"
        };

        Assert.True(app.MatchesApplication("ApplicationFrameHost", null, "Vendor.AppA_12345"));
        Assert.False(app.MatchesApplication("ApplicationFrameHost", null, "Vendor.AppB_99999"));

        var uiaPunctuationOnly = new CustomIntegrationUiaTarget
        {
            ControlType = CustomIntegrationUiaMatcher.ControlTypeEdit,
            AutomationId = "---",
            Name = "   ...  ",
            HelpText = "()",
            NormalizedFrame = new NormalizedAccessibilityFrame(0.1, 0.8, 0.8, 0.1)
        };
        Assert.False(uiaPunctuationOnly.HasOwnSemanticFingerprint);

        var nanCoord = new CustomIntegrationCoordinateTarget
        {
            HorizontalRatio = double.NaN,
            VerticalRatio = 0.9,
            BottomInset = 40
        };
        Assert.False(nanCoord.IsValid);
        Assert.False(nanCoord.TryComputeFocusPoint(0, 0, 1000, 800, out _, out _));

        var infCoord = new CustomIntegrationCoordinateTarget
        {
            HorizontalRatio = 0.5,
            VerticalRatio = double.PositiveInfinity,
            BottomInset = 40
        };
        Assert.False(infCoord.IsValid);
        Assert.False(infCoord.TryComputeFocusPoint(0, 0, 1000, 800, out _, out _));

        var invalidTarget = new CustomIntegrationInputTarget
        {
            Kind = CustomIntegrationTargetKind.WindowCoordinate,
            Coordinate = nanCoord
        };
        Assert.False(invalidTarget.IsValid);
    }

    [Fact]
    public void UiaMatcher_PermitsCoordinateFallbackClick_RejectsNonInputInteractiveControls()
    {
        Assert.False(CustomIntegrationUiaMatcher.PermitsCoordinateFallbackClick(CustomIntegrationUiaMatcher.ControlTypeButton, false, "Send"));
        Assert.False(CustomIntegrationUiaMatcher.PermitsCoordinateFallbackClick(CustomIntegrationUiaMatcher.ControlTypeCheckBox, false, "Remember"));
        Assert.False(CustomIntegrationUiaMatcher.PermitsCoordinateFallbackClick(CustomIntegrationUiaMatcher.ControlTypeHyperlink, false, "Docs"));
        Assert.False(CustomIntegrationUiaMatcher.PermitsCoordinateFallbackClick(CustomIntegrationUiaMatcher.ControlTypeMenuItem, false, "Copy"));
        Assert.False(CustomIntegrationUiaMatcher.PermitsCoordinateFallbackClick(CustomIntegrationUiaMatcher.ControlTypeRadioButton, false, "Mode"));

        Assert.True(CustomIntegrationUiaMatcher.PermitsCoordinateFallbackClick(CustomIntegrationUiaMatcher.ControlTypeEdit, false, "Message"));
        Assert.True(CustomIntegrationUiaMatcher.PermitsCoordinateFallbackClick(CustomIntegrationUiaMatcher.ControlTypeCustom, false, "Composer"));
        Assert.True(CustomIntegrationUiaMatcher.PermitsCoordinateFallbackClick(50033, false, "Canvas"));
        Assert.True(CustomIntegrationUiaMatcher.PermitsCoordinateFallbackClick(null, false, (string?)null));
    }

    [Fact]
    public void FocusAndCaptureHelpers_VerifyCacheKeyScanIndicesAndBoundsMargin()
    {
        var t1 = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddSeconds(5);

        var custom1 = new CustomApplicationIntegration
        {
            Id = "slack",
            ProcessName = "slack",
            IsEnabled = true,
            Target = new CustomIntegrationInputTarget
            {
                Kind = CustomIntegrationTargetKind.UiAutomation,
                UiAutomation = new CustomIntegrationUiaTarget { ControlType = CustomIntegrationUiaMatcher.ControlTypeEdit },
                CapturedAtUtc = t1
            }
        };
        var custom2 = custom1.Clone();
        custom2.Target!.CapturedAtUtc = t2;

        string k1 = AppComposerFocus.GetComposerCacheKey(new AppFocusTarget(1, 100, "custom:slack", custom1));
        string k2 = AppComposerFocus.GetComposerCacheKey(new AppFocusTarget(1, 100, "custom:slack", custom2));
        string builtInKey = AppComposerFocus.GetComposerCacheKey(new AppFocusTarget(1, 100, "wechat"));
        Assert.NotEqual(k1, k2);
        Assert.NotEqual(k1, builtInKey);

        var smallIndices = AppComposerFocus.BuildCandidateScanIndices(5, 180);
        Assert.Equal([0, 1, 2, 3, 4], smallIndices);

        var truncatedIndices = AppComposerFocus.BuildCandidateScanIndices(300, 180);
        Assert.Equal(180, truncatedIndices.Count);
        Assert.Contains(0, truncatedIndices);
        Assert.Contains(59, truncatedIndices);
        Assert.Contains(180, truncatedIndices);
        Assert.Contains(299, truncatedIndices);

        Assert.True(CustomIntegrationCaptureService.ContainsPointWithMargin(100, 100, 300, 140, 200, 120));
        Assert.True(CustomIntegrationCaptureService.ContainsPointWithMargin(100, 100, 300, 140, 92, 100, marginPx: 12));
        Assert.False(CustomIntegrationCaptureService.ContainsPointWithMargin(100, 100, 300, 140, 50, 120, marginPx: 12));
        Assert.False(CustomIntegrationCaptureService.ContainsPointWithMargin(100, 100, 100, 140, 100, 120));
    }

    [Fact]
    public async Task ViewModel_GuardsInFlightCaptureConflictRemovalConcurrencyAndReloadSanitization()
    {
        string path = CreateTempConfigPath();
        try
        {
            var config = new ConfigService(path);
            var validCoordTarget = new CustomIntegrationInputTarget
            {
                Kind = CustomIntegrationTargetKind.WindowCoordinate,
                Coordinate = new CustomIntegrationCoordinateTarget { HorizontalRatio = 0.5, VerticalRatio = 0.9 }
            };

            // Pre-populate conflicting enabled built-in + enabled custom integration; LoadIntegrations must sanitize it.
            config.Update(cfg =>
            {
                cfg.AppIntegrations["wechat"] = true;
                cfg.CustomAppIntegrations =
                [
                    new CustomApplicationIntegration
                    {
                        Id = "custom-wechat",
                        DisplayName = "WeChat Custom",
                        ProcessName = "WeChat",
                        IsEnabled = true,
                        Target = validCoordTarget
                    }
                ];
            });

            var firstCaptureStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstCaptureGate = new TaskCompletionSource<CustomIntegrationCaptureResult>(TaskCreationOptions.RunContinuationsAsynchronously);

            using var vm = new AppIntegrationViewModel(
                config,
                new FakeCaptureService((_, _) =>
                {
                    firstCaptureStarted.TrySetResult();
                    return firstCaptureGate.Task;
                }),
                (_, _) => Task.FromResult(AppFocusResult.ComposerFocused));

            Assert.Single(vm.CustomApplications);
            Assert.False(vm.CustomApplications[0].IsEnabled);

            // Turn built-in WeChat off, start recording custom WeChat, then re-enable built-in WeChat mid-flight.
            var builtInWeChat = vm.Applications.First(a => a.Id == "wechat");
            builtInWeChat.IsEnabled = false;
            var customWeChat = vm.CustomApplications[0];
            var recordWeChatTask = vm.RecordCustomIntegrationAsync(customWeChat);
            await firstCaptureStarted.Task;

            builtInWeChat.IsEnabled = true;
            firstCaptureGate.SetResult(new CustomIntegrationCaptureResult(
                CustomIntegrationCaptureStatus.SuccessWindowCoordinate,
                validCoordTarget));
            await recordWeChatTask;

            Assert.False(customWeChat.IsEnabled);
            Assert.False(config.Current.CustomAppIntegrations[0].IsEnabled);
            Assert.Equal(AppIntegrationNoticeTone.Warning, vm.NoticeTone);

            // Concurrency + in-flight removal test.
            var secondCaptureStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondCaptureGate = new TaskCompletionSource<CustomIntegrationCaptureResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            int captureCall = 0;

            using var vm2 = new AppIntegrationViewModel(
                config,
                new FakeCaptureService((_, ct) =>
                {
                    int call = Interlocked.Increment(ref captureCall);
                    if (call == 1)
                    {
                        var tcs = new TaskCompletionSource<CustomIntegrationCaptureResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                        ct.Register(() => tcs.TrySetCanceled(ct));
                        secondCaptureStarted.TrySetResult();
                        return tcs.Task;
                    }
                    return secondCaptureGate.Task;
                }),
                (_, _) => Task.FromResult(AppFocusResult.ComposerFocused));

            Assert.True(vm2.AddCustomApp("Notion", "Notion", @"C:\Notion\Notion.exe"));
            Assert.True(vm2.AddCustomApp("Linear", "Linear", @"C:\Linear\Linear.exe"));
            var notion = vm2.CustomApplications.First(a => a.ProcessName == "Notion");
            var linear = vm2.CustomApplications.First(a => a.ProcessName == "Linear");

            // Starting recording on item B while item A is recording keeps IsRecordingAny == true.
            var taskA = vm2.RecordCustomIntegrationAsync(notion);
            await secondCaptureStarted.Task;
            var taskB = vm2.RecordCustomIntegrationAsync(linear);
            await taskA;
            Assert.True(vm2.IsRecordingAny);
            Assert.True(linear.IsRecording);

            // Removing item B while recording is in-flight keeps item B removed and sets no success notice.
            vm2.RemoveCustomIntegration(linear);
            vm2.DismissNotice();
            secondCaptureGate.SetResult(new CustomIntegrationCaptureResult(
                CustomIntegrationCaptureStatus.SuccessWindowCoordinate,
                validCoordTarget));
            await taskB;
            Assert.DoesNotContain(linear, vm2.CustomApplications);
            Assert.False(vm2.HasNotice);
            Assert.False(vm2.IsRecordingAny);
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }
}
