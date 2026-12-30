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
    private sealed class FakeCaptureService(Func<AppIntegrationEntry, CancellationToken, Task<CustomIntegrationCaptureResult>> handler)
        : ICustomIntegrationCaptureService
    {
        public Task<CustomIntegrationCaptureResult> CaptureAsync(AppIntegrationEntry entry, CancellationToken ct) =>
            handler(entry, ct);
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
            out int score, out _);
        Assert.Equal(1, idx);
        Assert.True(score >= CustomIntegrationUiaMatcher.SemanticMatchThreshold);

        // Ambiguous ties must be rejected
        int ambiguousIdx = CustomIntegrationUiaMatcher.SelectBestCandidateIndex(
            target,
            [exactCandidate, exactCandidate],
            out int ambiguousScore, out bool ambiguous);
        Assert.True(ambiguous);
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
    public void Policy_SanitizeCatalogDropsDefaultsAndUnknowns()
    {
        Assert.True(AppIntegrationCatalog.TryGetById("antigravity", out var antigravity));
        var sanitized = CustomApplicationIntegrationPolicy.SanitizeCatalog(new Dictionary<string, CatalogApplicationIntegrationConfig>
        {
            ["unknown-app"] = new() { FocusMode = AppFocusMode.Off },
            ["antigravity"] = CatalogApplicationIntegrationConfig.DefaultFor(antigravity),
            ["wechat"] = new()
            {
                FocusMode = AppFocusMode.Off,
                NativeVoice = new AppNativeVoiceConfiguration
                {
                    IsEnabled = true,
                    Shortcut = "  Ctrl+M  ",
                    GestureMode = AppNativeVoiceGestureMode.Hold
                }
            }
        });

        Assert.Single(sanitized);
        Assert.True(sanitized.ContainsKey("wechat"));
        Assert.Equal(AppFocusMode.Off, sanitized["wechat"].FocusMode);
        Assert.Equal("Ctrl+M", sanitized["wechat"].NativeVoice.Shortcut);
        Assert.Equal(AppNativeVoiceGestureMode.Hold, sanitized["wechat"].NativeVoice.GestureMode);
    }

    [Fact]
    public void Policy_SanitizeDropsSelfCatalogAndDuplicates()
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
                FocusMode = AppFocusMode.Custom,
                Target = validTarget
            },
            new CustomApplicationIntegration
            {
                DisplayName = "WeChat Custom",
                ProcessName = "WeChat.exe",
                FocusMode = AppFocusMode.Custom,
                Target = validTarget
            },
            new CustomApplicationIntegration
            {
                DisplayName = "Slack",
                ProcessName = "slack.exe",
                ExecutablePath = @"C:\Users\User\AppData\Local\slack\app-1\slack.exe",
                FocusMode = AppFocusMode.Custom,
                Target = null // Allowed awaiting recording; IsFocusActive stays false
            },
            new CustomApplicationIntegration
            {
                DisplayName = "Slack Duplicate",
                ProcessName = "SLACK",
                ExecutablePath = @"C:\Users\User\AppData\Local\slack\app-2\slack.exe",
                FocusMode = AppFocusMode.Custom,
                Target = validTarget
            },
            new CustomApplicationIntegration
            {
                DisplayName = "Notion",
                ProcessName = "Notion.exe",
                FocusMode = AppFocusMode.Custom,
                Target = validTarget
            }
        ]);

        Assert.Equal(2, sanitized.Count);
        Assert.Equal("Slack", sanitized[0].DisplayName);
        Assert.Equal("slack", sanitized[0].ProcessName);
        Assert.Equal(AppFocusMode.Custom, sanitized[0].FocusMode);
        Assert.False(sanitized[0].IsFocusActive);
        Assert.False(sanitized[0].IsActive);

        Assert.Equal("Notion", sanitized[1].DisplayName);
        Assert.Equal("Notion", sanitized[1].ProcessName);
        Assert.True(sanitized[1].IsFocusActive);
        Assert.True(sanitized[1].IsActive);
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
                        FocusMode = AppFocusMode.Custom,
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
    public void IntegrationRows_ExpandOneAtATimeAndRevealNewApps()
    {
        string path = CreateTempConfigPath();
        try
        {
            using var vm = new AppIntegrationViewModel(new ConfigService(path));
            Assert.All(vm.Entries, entry => Assert.False(entry.IsExpanded));
            var first = vm.Entries[0];
            var second = vm.Entries[1];
            first.IsExpanded = true;
            second.IsExpanded = true;
            Assert.False(first.IsExpanded);
            Assert.True(second.IsExpanded);
            second.IsExpanded = false;
            Assert.All(vm.Entries, entry => Assert.False(entry.IsExpanded));

            first.IsExpanded = true;
            Assert.True(vm.AddCustomApp("NotesTest", "NotesTest", @"C:\NotesTest.exe"));
            var added = Assert.Single(vm.Entries, entry => entry.IsExpanded);
            Assert.Equal("NotesTest", added.DisplayName);
            vm.RefreshLocalization();
            Assert.True(added.IsExpanded);
            vm.RemoveIntegration(added);
            Assert.All(vm.Entries, entry => Assert.False(entry.IsExpanded));
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }

    [Fact]
    public async Task ViewModel_UnifiedCatalogCustomFocusAndUserAppWorkflow()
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

            // 2. Adding a catalog app (WeChat or Claude) is rejected because it already has a unified entry
            Assert.False(vm.AddCustomApp("WeChat Custom", "WeChat", @"C:\WeChat\WeChat.exe"));
            Assert.Equal(AppIntegrationNoticeTone.Info, vm.NoticeTone);
            Assert.False(vm.AddCustomApp("Claude Custom", "claude", @"C:\Claude\claude.exe"));

            // 3. Catalog app can record a custom focus target directly on its unified entry
            var weChat = vm.Entries.First(e => e.Id == AppIntegrationEntry.CatalogId("wechat"));
            Assert.Equal(AppFocusMode.BuiltIn, weChat.FocusMode);
            Assert.Equal(AppLocalization.Get("AppInt_Focus_Mode_BuiltIn"), weChat.FocusSummary);
            Assert.False(weChat.HasCustomFocusTarget);

            await vm.RecordCustomFocusAsync(weChat);
            Assert.True(weChat.HasCustomFocusTarget);
            Assert.Equal(AppFocusMode.Custom, weChat.FocusMode);
            Assert.Equal(AppIntegrationNoticeTone.Success, vm.NoticeTone);

            // 4. Test focus reports success
            await vm.TestCustomFocusAsync(weChat);
            Assert.True(weChat.HasTestStatus);
            Assert.Equal(AppLocalization.Get("AppInt_Test_Success"), weChat.TestStatusText);

            // 5. Switching back to BuiltIn preserves the recorded custom target
            weChat.IsFocusBuiltIn = true;
            Assert.Equal(AppFocusMode.BuiltIn, weChat.FocusMode);
            Assert.True(weChat.HasCustomFocusTarget);
            Assert.Equal(AppFocusMode.BuiltIn, config.Current.CatalogAppIntegrations["wechat"].FocusMode);
            Assert.NotNull(config.Current.CatalogAppIntegrations["wechat"].CustomFocusTarget);

            // 6. Adding a new user app defaults to FocusMode = Custom (unrecorded, inactive) and NativeVoice OFF
            Assert.True(vm.AddCustomApp("Slack", "Slack", @"C:\Slack\Slack.exe"));
            Assert.False(vm.AddCustomApp("Slack Duplicate", "slack.exe", @"C:\Slack\slack.exe"));
            var slack = vm.Entries.First(e => e.DisplayName == "Slack");
            Assert.True(slack.IsRemovable);
            Assert.Equal(AppFocusMode.Custom, slack.FocusMode);
            Assert.False(slack.HasCustomFocusTarget);
            Assert.False(slack.IsFocusActive);
            Assert.Equal(AppLocalization.Get("AppInt_Custom_Badge_Unrecorded"), slack.FocusSummary);
            Assert.False(slack.IsNativeVoiceActive);

            // 7. Record target on user app -> becomes active
            await vm.RecordCustomFocusAsync(slack);
            Assert.True(slack.HasCustomFocusTarget);
            Assert.True(slack.IsFocusActive);
            Assert.Equal(AppLocalization.Get("AppInt_Focus_Mode_Custom"), slack.FocusSummary);

            // 8. DisableAll turns off focus & native voice on all entries; EnableAll turns focus back on only
            slack.IsNativeVoiceEnabled = false;
            var antigravity = vm.Entries.First(e => e.Id == AppIntegrationEntry.CatalogId("antigravity"));
            antigravity.IsNativeVoiceEnabled = true;
            vm.DisableAll();
            Assert.Equal(AppFocusMode.Off, weChat.FocusMode);
            Assert.Equal(AppFocusMode.Off, slack.FocusMode);
            Assert.Equal(AppLocalization.Get("AppInt_Focus_Mode_Off"), slack.FocusSummary);
            Assert.False(antigravity.IsNativeVoiceActive);

            vm.EnableAll();
            Assert.Equal(AppFocusMode.BuiltIn, weChat.FocusMode);
            Assert.Equal(AppFocusMode.Custom, slack.FocusMode);
            Assert.False(antigravity.IsNativeVoiceActive);

            // 9. Remove user app removes and persists
            vm.RemoveIntegration(slack);
            Assert.DoesNotContain(vm.Entries, e => e.Id == slack.Id);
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
            var item = vm.Entries.First(e => e.DisplayName == "Slack");

            // Sensitive field blocked -> stays unrecorded & inactive
            await vm.RecordCustomFocusAsync(item);
            Assert.False(item.HasCustomFocusTarget);
            Assert.False(item.IsFocusActive);
            Assert.Equal(AppIntegrationNoticeTone.Warning, vm.NoticeTone);

            // Coordinate fallback capture succeeds and activates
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

            await vm.RecordCustomFocusAsync(item);
            Assert.True(item.HasCustomFocusTarget);
            Assert.True(item.IsFocusActive);
            Assert.Equal(CustomIntegrationTargetKind.WindowCoordinate, item.Entry.CustomFocusTarget!.Kind);

            // Test focus failure sets failure message
            await vm.TestCustomFocusAsync(item);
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
            "AppInt_Column_App",
            "AppInt_VoiceMode_On",
            "AppInt_VoiceMode_Off",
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

        var customTarget1 = new CustomIntegrationInputTarget
        {
            Kind = CustomIntegrationTargetKind.UiAutomation,
            UiAutomation = new CustomIntegrationUiaTarget { ControlType = CustomIntegrationUiaMatcher.ControlTypeEdit },
            CapturedAtUtc = t1
        };
        var customTarget2 = customTarget1.Clone();
        customTarget2.CapturedAtUtc = t2;

        string k1 = AppComposerFocus.GetComposerCacheKey(new AppFocusTarget(1, 100, "user:slack", "Slack", customTarget1));
        string k2 = AppComposerFocus.GetComposerCacheKey(new AppFocusTarget(1, 100, "user:slack", "Slack", customTarget2));
        string builtInKey = AppComposerFocus.GetComposerCacheKey(new AppFocusTarget(1, 100, "wechat", "WeChat"));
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
    public async Task ViewModel_GuardsInFlightCaptureConcurrencyAndRemoval()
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
            var notion = vm2.Entries.First(a => a.DisplayName == "Notion");
            var linear = vm2.Entries.First(a => a.DisplayName == "Linear");

            // Starting recording on item B while item A is recording keeps IsRecordingAny == true.
            var taskA = vm2.RecordCustomFocusAsync(notion);
            await secondCaptureStarted.Task;
            var taskB = vm2.RecordCustomFocusAsync(linear);
            await taskA;
            Assert.True(vm2.IsRecordingAny);
            Assert.True(linear.IsRecording);

            // Removing item B while recording is in-flight keeps item B removed and sets no success notice.
            vm2.RemoveIntegration(linear);
            vm2.DismissNotice();
            secondCaptureGate.SetResult(new CustomIntegrationCaptureResult(
                CustomIntegrationCaptureStatus.SuccessWindowCoordinate,
                validCoordTarget));
            await taskB;
            Assert.DoesNotContain(linear, vm2.Entries);
            Assert.False(vm2.HasNotice);
            Assert.False(vm2.IsRecordingAny);
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }
}
