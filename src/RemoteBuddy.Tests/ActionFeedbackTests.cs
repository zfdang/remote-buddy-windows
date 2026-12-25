// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public class ActionFeedbackTests
{
    [Fact]
    public void SuccessMergesRepeatsAndMultipleActionsWithinWindow()
    {
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var logs = new List<string>();
        var center = new ActionFeedbackCenter(
            now: () => now,
            successDuration: TimeSpan.FromSeconds(1.3),
            failureDuration: TimeSpan.FromSeconds(8),
            mergeWindow: TimeSpan.FromSeconds(2),
            log: logs.Add);

        center.RecordSuccess(nameof(ButtonAction.Screenshot), "截屏");
        Assert.NotNull(center.CurrentPresentation);
        Assert.Equal(ActionFeedbackKind.Success, center.CurrentPresentation.Kind);
        Assert.Equal("已执行「截屏」", center.CurrentPresentation.Title);
        Assert.Equal(1, center.CurrentPresentation.Count);

        now = now.AddSeconds(0.4);
        center.RecordSuccess(nameof(ButtonAction.Screenshot), "截屏");
        Assert.Equal("已执行「截屏」×2", center.CurrentPresentation!.Title);
        Assert.Equal(2, center.CurrentPresentation.Count);

        now = now.AddSeconds(0.3);
        center.RecordSuccess(nameof(ButtonAction.ShowDesktop), "显示桌面");
        Assert.Equal("已执行 3 个动作", center.CurrentPresentation!.Title);
        Assert.Equal(3, center.CurrentPresentation.Count);

        // After the window expires, the counter resets cleanly.
        now = now.AddSeconds(2.0);
        center.RecordSuccess(nameof(ButtonAction.Copy), "复制");
        Assert.Equal("已执行「复制」", center.CurrentPresentation!.Title);
        Assert.Equal(1, center.CurrentPresentation.Count);
        Assert.Equal(4, logs.Count);
    }

    [Fact]
    public void FailureSuppressesSuccess_SupportsHoverPause_AndTriggersRecoveryOnce()
    {
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var logs = new List<string>();
        int recovered = 0;
        var center = new ActionFeedbackCenter(
            now: () => now,
            successDuration: TimeSpan.FromSeconds(1.3),
            failureDuration: TimeSpan.FromSeconds(8),
            mergeWindow: TimeSpan.FromSeconds(2),
            log: logs.Add);

        center.RecordFailure(
            "voice_shortcut",
            "语音输入",
            "操作失败，可能需要管理员权限。",
            "以管理员身份重启",
            () => recovered++);

        Assert.NotNull(center.CurrentPresentation);
        Assert.Equal(ActionFeedbackKind.Failure, center.CurrentPresentation.Kind);
        Assert.Equal("「语音输入」未执行", center.CurrentPresentation.Title);
        Assert.Equal("以管理员身份重启", center.CurrentPresentation.RecoveryActionText);

        // Success while a failure card is active is suppressed.
        var suppressed = center.RecordSuccess(nameof(ButtonAction.Screenshot), "截屏");
        Assert.Null(suppressed);
        Assert.Equal(ActionFeedbackKind.Failure, center.CurrentPresentation.Kind);
        Assert.Equal("voice_shortcut", center.CurrentPresentation.ActionId);

        // Privacy check: logs never include sensitive display names or messages.
        Assert.DoesNotContain(logs, line => line.Contains("语音输入") || line.Contains("管理员权限"));

        // Hovering pauses remaining failure time and resumes accurately.
        now = now.AddSeconds(3);
        Assert.Null(center.SetHovering(true));
        now = now.AddSeconds(10);
        TimeSpan? resumed = center.SetHovering(false);
        Assert.Equal(TimeSpan.FromSeconds(5), resumed);

        // Same failure within merge window increments count.
        now = now.AddSeconds(0.5);
        center.RecordFailure(
            "voice_shortcut",
            "语音输入",
            "操作失败，可能需要管理员权限。",
            "以管理员身份重启",
            () => recovered++);
        Assert.Equal("「语音输入」未执行 ×2", center.CurrentPresentation!.Title);
        Assert.Equal(2, center.CurrentPresentation.Count);

        // Triggering recovery dismisses presentation and runs callback.
        center.TriggerRecoveryAction();
        Assert.Equal(1, recovered);
        Assert.Null(center.CurrentPresentation);

        // After failure dismissal, successes present again.
        center.RecordSuccess(nameof(ButtonAction.Screenshot), "截屏");
        Assert.Equal(ActionFeedbackKind.Success, center.CurrentPresentation?.Kind);
    }

    [Fact]
    public void VisibilityFlagsGateSuccessAndFailureIndependently()
    {
        bool hideAll = false;
        bool hideSuccess = true;
        var center = new ActionFeedbackCenter(
            hideAllFeedback: () => hideAll,
            hideSuccessFeedback: () => hideSuccess);

        // Default: successes hidden, failures and statuses shown.
        Assert.Null(center.RecordSuccess(nameof(ButtonAction.Screenshot), "截屏"));
        Assert.Null(center.CurrentPresentation);
        Assert.NotNull(center.RecordStatus("temp", "临时语音快捷键", "已切换"));
        Assert.NotNull(center.RecordFailure("voice", "语音输入", "需要管理员权限"));

        // Hide all suppresses everything.
        center.Dismiss();
        hideAll = true;
        hideSuccess = false;
        Assert.Null(center.RecordSuccess(nameof(ButtonAction.Screenshot), "截屏"));
        Assert.Null(center.RecordStatus("temp", "临时语音快捷键", "已切换"));
        Assert.Null(center.RecordFailure("voice", "语音输入", "需要管理员权限"));

        // Both off shows everything.
        hideAll = false;
        Assert.NotNull(center.RecordSuccess(nameof(ButtonAction.Screenshot), "截屏"));
    }

    [Fact]
    public void ButtonActionCatalog_SuccessPolicyAndDisplayNamesMatchExpectations()
    {
        Assert.True(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.Screenshot));
        Assert.True(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.Copy));
        Assert.True(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.CustomShortcut));
        Assert.True(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.CustomShortcutSequence));
        Assert.True(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.OpenChrome));
        Assert.True(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.TextSnippet));

        Assert.False(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.Disabled));
        Assert.False(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.DirectPassthrough));
        Assert.False(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.RepeatSingleClick));
        Assert.False(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.AppSwitcher));
        Assert.False(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.OpenCommonPhrases));
        Assert.False(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.ToggleVoice));
        Assert.False(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.ArrowLeft));
        Assert.False(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.ScrollDown));
        Assert.False(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.VolumeUp));
        Assert.False(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.DeleteBackward));

        Assert.Equal("Ctrl+Shift+P", ButtonActionCatalog.FormatFeedbackActionName(
            new ConfiguredButtonAction { Action = ButtonAction.CustomShortcut, Shortcut = " Ctrl+Shift+P " }));
        Assert.Equal("Ctrl+Shift+D → RAlt", ButtonActionCatalog.FormatFeedbackActionName(
            new ConfiguredButtonAction
            {
                Action = ButtonAction.CustomShortcutSequence,
                Shortcut = "Ctrl+Shift+D",
                SecondaryShortcut = "RAlt",
                SecondaryShortcutDelayMs = 0
            }));
        Assert.Equal("Ctrl+Shift+D → 50ms → RAlt", ButtonActionCatalog.FormatFeedbackActionName(
            new ConfiguredButtonAction
            {
                Action = ButtonAction.CustomShortcutSequence,
                Shortcut = "Ctrl+Shift+D",
                SecondaryShortcut = "RAlt",
                SecondaryShortcutDelayMs = 50
            }));
        Assert.Equal(ButtonActionCatalog.GetDisplayName(ButtonAction.CustomShortcutSequence),
            ButtonActionCatalog.FormatFeedbackActionName(new ConfiguredButtonAction
            {
                Action = ButtonAction.CustomShortcutSequence,
                Shortcut = "Ctrl+Shift+D"
            }));
        Assert.Equal("我的终端", ButtonActionCatalog.FormatFeedbackActionName(
            new ConfiguredButtonAction { Action = ButtonAction.OpenCustomApplication, ApplicationProfileId = "id-1" },
            _ => "我的终端"));
        Assert.Equal("example.com", ButtonActionCatalog.FormatFeedbackActionName(
            new ConfiguredButtonAction { Action = ButtonAction.OpenUrl, Url = "https://example.com/secret" }));
        Assert.Equal("直接输入短语", ButtonActionCatalog.FormatFeedbackActionName(
            new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "机密内容" }));
    }

    [Fact]
    public void DismissedPresentation_ResetsMergeCounters_ForSuccessAndFailure()
    {
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var center = new ActionFeedbackCenter(now: () => now, hideSuccessFeedback: () => false);

        center.RecordSuccess(nameof(ButtonAction.Screenshot), "截屏");
        Assert.Equal("已执行「截屏」", center.CurrentPresentation!.Title);
        center.Dismiss();
        now = now.AddMilliseconds(200);
        center.RecordSuccess(nameof(ButtonAction.Screenshot), "截屏");
        Assert.True(center.CurrentPresentation!.Title == "已执行「截屏」",
            "a dismissed success card must not merge the next action into it");

        center.Dismiss();
        center.RecordFailure("voice_shortcut", "语音输入", "需要管理员权限");
        Assert.Equal("「语音输入」未执行", center.CurrentPresentation!.Title);
        center.Dismiss();
        now = now.AddMilliseconds(200);
        center.RecordFailure("voice_shortcut", "语音输入", "需要管理员权限");
        Assert.True(center.CurrentPresentation!.Title == "「语音输入」未执行",
            "a dismissed failure card must not merge the next failure into it");
    }
}
