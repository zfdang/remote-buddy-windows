// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public sealed class ButtonActionCatalogTests
{
    [Fact]
    public void VisibleCategories_IncludesDirectPassthroughOnlyForSupportedSingleClick()
    {
        foreach (var button in new[] { RemoteButton.Up, RemoteButton.Down, RemoteButton.Left, RemoteButton.Right, RemoteButton.Ok })
        {
            Assert.Contains(ButtonActionCategory.DirectPassthrough,
                ButtonActionCatalog.GetVisibleCategories(button, ButtonTrigger.SingleClick));
            Assert.DoesNotContain(ButtonActionCategory.DirectPassthrough,
                ButtonActionCatalog.GetVisibleCategories(button, ButtonTrigger.DoubleClick));
            Assert.DoesNotContain(ButtonActionCategory.DirectPassthrough,
                ButtonActionCatalog.GetVisibleCategories(button, ButtonTrigger.LongPress));
        }

        foreach (var unsupported in new[] { RemoteButton.Home, RemoteButton.Back, RemoteButton.Power, RemoteButton.VolumeUp, RemoteButton.VolumeDown, RemoteButton.Menu, RemoteButton.YouTube })
        {
            Assert.DoesNotContain(ButtonActionCategory.DirectPassthrough,
                ButtonActionCatalog.GetVisibleCategories(unsupported, ButtonTrigger.SingleClick));
            Assert.DoesNotContain(ButtonAction.DirectPassthrough,
                ButtonActionCatalog.GetPickerActions(new HashSet<PresetApplication>(), ButtonAction.Disabled, unsupported, ButtonTrigger.SingleClick));
        }
    }

    [Fact]
    public void DirectPassthrough_TargetLabelsHelpAndEffectiveActionsCoverDirectionsAndOkToSpace()
    {
        Assert.Equal("↑ · VK 0x26", ButtonActionCatalog.GetDirectPassthroughBadgeLabel(RemoteButton.Up));
        Assert.Equal("↓ · VK 0x28", ButtonActionCatalog.GetDirectPassthroughBadgeLabel(RemoteButton.Down));
        Assert.Equal("← · VK 0x25", ButtonActionCatalog.GetDirectPassthroughBadgeLabel(RemoteButton.Left));
        Assert.Equal("→ · VK 0x27", ButtonActionCatalog.GetDirectPassthroughBadgeLabel(RemoteButton.Right));
        Assert.Equal("空格 · VK 0x20", ButtonActionCatalog.GetDirectPassthroughBadgeLabel(RemoteButton.Ok));
        Assert.Null(ButtonActionCatalog.GetDirectPassthroughBadgeLabel(RemoteButton.Back));

        Assert.Contains("空格", ButtonActionCatalog.GetDirectPassthroughHelpText(RemoteButton.Ok));
        Assert.Contains("VK 0x20", ButtonActionCatalog.GetDirectPassthroughHelpText(RemoteButton.Ok));
        Assert.Contains("VK 0x27", ButtonActionCatalog.GetDirectPassthroughHelpText(RemoteButton.Right));
        Assert.Contains("（空格，VK 0x20）", ButtonActionCatalog.GetDirectPassthroughActiveNote(RemoteButton.Ok));

        var okMapping = new ButtonMapping
        {
            Button = RemoteButton.Ok,
            SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough },
            DoubleClick = new ConfiguredButtonAction { Action = ButtonAction.Escape },
            LongPress = new ConfiguredButtonAction { Action = ButtonAction.RepeatSingleClick }
        };
        Assert.Equal(ButtonAction.DirectPassthrough, okMapping.GetEffectiveAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.Disabled, okMapping.GetEffectiveAction(ButtonTrigger.DoubleClick).Action);
        Assert.Equal(ButtonAction.Disabled, okMapping.GetEffectiveAction(ButtonTrigger.LongPress).Action);

        var backMapping = new ButtonMapping
        {
            Button = RemoteButton.Back,
            SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough }
        };
        Assert.Equal(ButtonAction.Disabled, backMapping.GetEffectiveAction(ButtonTrigger.SingleClick).Action);
    }

    [Fact]
    public void DirectPassthroughRepeatTiming_ValidatesBoundsAndWindowsSettings()
    {
        Assert.Equal(new DirectPassthroughRepeatTiming(500, 33), DirectPassthroughRepeatTiming.FromWindowsKeyboardSettings(1, 31));
        Assert.Equal(new DirectPassthroughRepeatTiming(500, 120), DirectPassthroughRepeatTiming.FromWindowsKeyboardSettings(1, 15));
        Assert.Equal(new DirectPassthroughRepeatTiming(250, 400), DirectPassthroughRepeatTiming.FromWindowsKeyboardSettings(0, 0));
        Assert.Equal(new DirectPassthroughRepeatTiming(1000, 33), DirectPassthroughRepeatTiming.FromWindowsKeyboardSettings(99, 99));

        int previousInterval = int.MaxValue;
        for (int speed = 0; speed <= 31; speed++)
        {
            var timing = DirectPassthroughRepeatTiming.FromWindowsKeyboardSettings(1, speed);
            Assert.InRange(timing.RepeatIntervalMilliseconds, 33, 400);
            Assert.True(timing.RepeatIntervalMilliseconds <= previousInterval);
            previousInterval = timing.RepeatIntervalMilliseconds;
        }

        Assert.Equal(new DirectPassthroughRepeatTiming(100, 15), DirectPassthroughRepeatTiming.FromMilliseconds(20, 5));
        Assert.Null(DirectPassthroughRepeatTiming.FromMilliseconds(500, 0));
        Assert.Null(DirectPassthroughRepeatTiming.FromMilliseconds(0, 50));
        Assert.Null(DirectPassthroughRepeatTiming.FromMilliseconds(5001, 50));
        Assert.Null(DirectPassthroughRepeatTiming.FromMilliseconds(500, 2001));
    }

    [Fact]
    public void PickerActions_FiltersPresetApplicationsByInstallationAndPlacesCustomLast()
    {
        var installed = new HashSet<PresetApplication> { PresetApplication.WeChat, PresetApplication.VSCode };
        var actions = ButtonActionCatalog.GetPickerActions(
            installed,
            currentAction: ButtonAction.OpenCursor,
            button: RemoteButton.Home,
            trigger: ButtonTrigger.SingleClick);

        Assert.Contains(ButtonAction.OpenWeChat, actions);
        Assert.Contains(ButtonAction.OpenVSCode, actions);
        Assert.Contains(ButtonAction.OpenCursor, actions); // Current selection retained even if uninstalled
        Assert.DoesNotContain(ButtonAction.OpenSpotify, actions);
        Assert.DoesNotContain(ButtonAction.DirectPassthrough, actions);
        Assert.DoesNotContain(ButtonAction.Disabled, actions);
        Assert.DoesNotContain(ButtonAction.RepeatSingleClick, actions);
        Assert.Equal(ButtonAction.OpenCustomApplication, actions[^1]);
        Assert.Contains(ButtonAction.MinimizeWindow, actions);
        Assert.Equal(ButtonActionCategory.BasicKeys, ButtonActionCatalog.GetCategory(ButtonAction.MinimizeWindow));
    }

    [Theory]
    [InlineData("https://example.com/path", true, "example.com")]
    [InlineData("http://localhost:8080", true, "localhost")]
    [InlineData("ms-settings:bluetooth", true, "ms-settings:bluetooth")]
    [InlineData("obsidian://open?vault=notes", true, "obsidian://open?vault=notes")]
    [InlineData("file:///C:/Windows/System32/calc.exe", false, null)]
    [InlineData("javascript:alert(1)", false, null)]
    [InlineData("data:text/html,hi", false, null)]
    [InlineData("vbscript:msgbox(1)", false, null)]
    [InlineData("https://", false, null)]
    [InlineData("not a url", false, null)]
    public void CustomActionUrlPolicy_ValidatesAndFormatsSafely(string raw, bool expectedValid, string? expectedSummary)
    {
        bool valid = CustomActionUrlPolicy.TryValidateUrl(raw, out _);
        Assert.Equal(expectedValid, valid);
        if (expectedValid)
        {
            Assert.Equal(expectedSummary, CustomActionUrlPolicy.SummaryLabel(raw));
        }
    }

    [Fact]
    public void FormatActionSummary_MatchesMacOSCompactAndDetailedRules()
    {
        var passthrough = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough };
        Assert.Equal("↑ 直通", ButtonActionCatalog.FormatActionSummary(RemoteButton.Up, ButtonTrigger.SingleClick, passthrough, passthrough));
        Assert.Equal("按键直通 (↑ · VK 0x26)", ButtonActionCatalog.FormatActionSummary(RemoteButton.Up, ButtonTrigger.SingleClick, passthrough, passthrough, detailed: true));
        Assert.Equal("空格 直通", ButtonActionCatalog.FormatActionSummary(RemoteButton.Ok, ButtonTrigger.SingleClick, passthrough, passthrough));
        Assert.Equal("按键直通 (空格 · VK 0x20)", ButtonActionCatalog.FormatActionSummary(RemoteButton.Ok, ButtonTrigger.SingleClick, passthrough, passthrough, detailed: true));
        Assert.Equal("-", ButtonActionCatalog.FormatActionSummary(RemoteButton.Up, ButtonTrigger.DoubleClick, ConfiguredButtonAction.Disabled, passthrough));
        Assert.Equal("-", ButtonActionCatalog.FormatActionSummary(RemoteButton.Ok, ButtonTrigger.LongPress, ConfiguredButtonAction.Disabled, passthrough));

        var copy = new ConfiguredButtonAction { Action = ButtonAction.Copy };
        Assert.Equal("复制", ButtonActionCatalog.FormatActionSummary(RemoteButton.Home, ButtonTrigger.SingleClick, copy, copy));
        Assert.Equal("复制 (Ctrl+C)", ButtonActionCatalog.FormatActionSummary(RemoteButton.Home, ButtonTrigger.SingleClick, copy, copy, detailed: true));

        var customApp = new ConfiguredButtonAction { Action = ButtonAction.OpenCustomApplication, ApplicationProfileId = "p1" };
        Assert.Equal("MyApp", ButtonActionCatalog.FormatActionSummary(RemoteButton.Home, ButtonTrigger.SingleClick, customApp, customApp, _ => "MyApp"));
    }

    [Theory]
    [InlineData(RemoteModelType.XiaomiRC003)]
    [InlineData(RemoteModelType.T1Remote)]
    public void DirectPassthrough_NativeKeyboardModelsDoNotExposeSoftwarePassthroughOrSpaceCopy(RemoteModelType modelType)
    {
        Assert.DoesNotContain(ButtonActionCategory.DirectPassthrough,
            ButtonActionCatalog.GetVisibleCategories(RemoteButton.Ok, ButtonTrigger.SingleClick, modelType));
        Assert.DoesNotContain(ButtonAction.DirectPassthrough,
            ButtonActionCatalog.GetPickerActions(new HashSet<PresetApplication>(), ButtonAction.Disabled, RemoteButton.Ok, ButtonTrigger.SingleClick, modelType));
        Assert.Null(ButtonActionCatalog.GetDirectPassthroughBadgeLabel(RemoteButton.Ok, modelType));

        string helpText = ButtonActionCatalog.GetDirectPassthroughHelpText(RemoteButton.Ok, modelType);
        string activeNote = ButtonActionCatalog.GetDirectPassthroughActiveNote(RemoteButton.Ok, modelType);
        Assert.DoesNotContain("空格", helpText);
        Assert.DoesNotContain("VK 0x20", helpText);
        Assert.DoesNotContain("空格", activeNote);
        Assert.DoesNotContain("VK 0x20", activeNote);

        var passthrough = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough };
        Assert.Equal("原生 Enter",
            ButtonActionCatalog.FormatActionSummary(RemoteButton.Ok, ButtonTrigger.SingleClick, passthrough, passthrough, detailed: false, modelType: modelType));
        Assert.Equal("系统原生键盘输入（不叠加自定义动作）",
            ButtonActionCatalog.FormatActionSummary(RemoteButton.Ok, ButtonTrigger.SingleClick, passthrough, passthrough, detailed: true, modelType: modelType));
    }

    [Fact]
    public void ConfiguredButtonAction_ArgumentsNormalizeCloneEqualityAndHoldRepeatRules()
    {
        var withArgs = new ConfiguredButtonAction
        {
            Action = ButtonAction.OpenCustomApplication,
            ApplicationProfileId = "app1",
            Arguments = "  /id AudioPlaybackDiagnostic  "
        };
        withArgs.Normalize();
        Assert.Equal("/id AudioPlaybackDiagnostic", withArgs.Arguments);

        var cloned = withArgs.Clone();
        Assert.Equal(withArgs, cloned);
        Assert.Equal(withArgs.GetHashCode(), cloned.GetHashCode());

        var differentArgs = withArgs.Clone();
        differentArgs.Arguments = "/id NetworkDiagnosticsWeb";
        Assert.NotEqual(withArgs, differentArgs);

        var whitespaceArgs = new ConfiguredButtonAction
        {
            Action = ButtonAction.OpenCustomApplication,
            ApplicationProfileId = "app1",
            Arguments = "   "
        };
        whitespaceArgs.Normalize();
        Assert.Null(whitespaceArgs.Arguments);

        var nonCustomApp = new ConfiguredButtonAction
        {
            Action = ButtonAction.OpenUrl,
            Url = "https://example.com",
            Arguments = "/id AudioPlaybackDiagnostic"
        };
        nonCustomApp.Normalize();
        Assert.Null(nonCustomApp.Arguments);
        Assert.Null(nonCustomApp.Clone().Arguments);

        // Hold-repeat is allowed for OpenCustomApplication without arguments, blocked when arguments are set
        var withoutArgs = new ConfiguredButtonAction
        {
            Action = ButtonAction.OpenCustomApplication,
            ApplicationProfileId = "app1"
        };
        Assert.True(ButtonActionCatalog.CanRepeatOnHold(withoutArgs));
        Assert.False(ButtonActionCatalog.CanRepeatOnHold(withArgs));

        var mappingWithArgs = new ButtonMapping
        {
            Button = RemoteButton.YouTube,
            SingleClick = withArgs,
            LongPress = new ConfiguredButtonAction { Action = ButtonAction.RepeatSingleClick }
        };
        Assert.Equal(ButtonAction.Disabled, mappingWithArgs.GetEffectiveAction(ButtonTrigger.LongPress).Action);

        var mappingWithoutArgs = new ButtonMapping
        {
            Button = RemoteButton.YouTube,
            SingleClick = withoutArgs,
            LongPress = new ConfiguredButtonAction { Action = ButtonAction.RepeatSingleClick }
        };
        Assert.Equal(ButtonAction.RepeatSingleClick, mappingWithoutArgs.GetEffectiveAction(ButtonTrigger.LongPress).Action);
    }
}
