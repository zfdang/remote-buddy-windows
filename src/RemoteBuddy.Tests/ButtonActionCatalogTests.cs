// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public sealed class ButtonActionCatalogTests
{
    [Fact]
    public void VisibleCategories_IncludesDirectPassthroughForInterceptionCapableSingleClickOnly()
    {
        foreach (var button in new[] { RemoteButton.Up, RemoteButton.Down, RemoteButton.Left, RemoteButton.Right, RemoteButton.Ok, RemoteButton.Home, RemoteButton.Back, RemoteButton.Menu, RemoteButton.VolumeUp, RemoteButton.YouTube })
        {
            Assert.Contains(ButtonActionCategory.DirectPassthrough,
                ButtonActionCatalog.GetVisibleCategories(button, ButtonTrigger.SingleClick));
            Assert.DoesNotContain(ButtonActionCategory.DirectPassthrough,
                ButtonActionCatalog.GetVisibleCategories(button, ButtonTrigger.DoubleClick));
            Assert.DoesNotContain(ButtonActionCategory.DirectPassthrough,
                ButtonActionCatalog.GetVisibleCategories(button, ButtonTrigger.LongPress));
        }

        // Voice and G10S system-owned Power do not expose DirectPassthrough.
        Assert.DoesNotContain(ButtonActionCategory.DirectPassthrough,
            ButtonActionCatalog.GetVisibleCategories(RemoteButton.Voice, ButtonTrigger.SingleClick));
        Assert.DoesNotContain(ButtonActionCategory.DirectPassthrough,
            ButtonActionCatalog.GetVisibleCategories(RemoteButton.Power, ButtonTrigger.SingleClick, RemoteModelType.G10SProBT));
        Assert.DoesNotContain(ButtonAction.DirectPassthrough,
            ButtonActionCatalog.GetPickerActions(new HashSet<PresetApplication>(), ButtonAction.Disabled, RemoteButton.Power, ButtonTrigger.SingleClick, RemoteModelType.G10SProBT));
    }

    [Fact]
    public void DirectPassthrough_IsUnifiedNativePassthroughAcrossAllSupportedButtons()
    {
        Assert.Null(ButtonActionCatalog.GetDirectPassthroughBadgeLabel(RemoteButton.Up));
        Assert.Null(ButtonActionCatalog.GetDirectPassthroughBadgeLabel(RemoteButton.Ok));
        Assert.Null(ButtonActionCatalog.GetDirectPassthroughBadgeLabel(RemoteButton.Back));

        Assert.Contains("不拦截", ButtonActionCatalog.GetDirectPassthroughHelpText(RemoteButton.Ok));
        Assert.Contains("不会拦截", ButtonActionCatalog.GetDirectPassthroughActiveNote(RemoteButton.Ok));

        var okMapping = new ButtonMapping
        {
            Button = RemoteButton.Ok,
            SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough },
            DoubleClick = new ConfiguredButtonAction { Action = ButtonAction.Escape },
            LongPress = new ConfiguredButtonAction { Action = ButtonAction.RepeatSingleClick }
        };
        Assert.Equal(ButtonAction.DirectPassthrough, okMapping.GetEffectiveAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.DirectPassthrough, okMapping.GetEffectiveAction(ButtonTrigger.DoubleClick).Action);
        Assert.Equal(ButtonAction.DirectPassthrough, okMapping.GetEffectiveAction(ButtonTrigger.LongPress).Action);

        var backMapping = new ButtonMapping
        {
            Button = RemoteButton.Back,
            SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough }
        };
        Assert.Equal(ButtonAction.DirectPassthrough, backMapping.GetEffectiveAction(ButtonTrigger.SingleClick).Action);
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
        Assert.Contains(ButtonAction.DirectPassthrough, actions);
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
    public void FormatActionSummary_MatchesUnifiedPassthroughAndDetailedRules()
    {
        var passthrough = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough };
        Assert.Equal("按键直通", ButtonActionCatalog.FormatActionSummary(RemoteButton.Up, ButtonTrigger.SingleClick, passthrough, passthrough));
        Assert.Equal("按键直通", ButtonActionCatalog.FormatActionSummary(RemoteButton.Up, ButtonTrigger.SingleClick, passthrough, passthrough, detailed: true));
        Assert.Equal("按键直通", ButtonActionCatalog.FormatActionSummary(RemoteButton.Ok, ButtonTrigger.SingleClick, passthrough, passthrough));
        Assert.Equal("按键直通", ButtonActionCatalog.FormatActionSummary(RemoteButton.Ok, ButtonTrigger.SingleClick, passthrough, passthrough, detailed: true));
        Assert.Equal("—", ButtonActionCatalog.FormatActionSummary(RemoteButton.Up, ButtonTrigger.DoubleClick, ConfiguredButtonAction.Disabled, passthrough));
        Assert.Equal("—", ButtonActionCatalog.FormatActionSummary(RemoteButton.Ok, ButtonTrigger.LongPress, ConfiguredButtonAction.Disabled, passthrough));
        Assert.Equal("系统管理", ButtonActionCatalog.FormatActionSummary(RemoteButton.Power, ButtonTrigger.SingleClick, ConfiguredButtonAction.Disabled, ConfiguredButtonAction.Disabled, modelType: RemoteModelType.G10SProBT));
        Assert.Equal("不支持", ButtonActionCatalog.FormatActionSummary(RemoteButton.Back, ButtonTrigger.DoubleClick, ConfiguredButtonAction.Disabled, new ConfiguredButtonAction { Action = ButtonAction.Escape }, modelType: RemoteModelType.G10SProBT));
        Assert.Equal("不支持", ButtonActionCatalog.FormatActionSummary(RemoteButton.Back, ButtonTrigger.LongPress, ConfiguredButtonAction.Disabled, new ConfiguredButtonAction { Action = ButtonAction.Escape }, modelType: RemoteModelType.G10SProBT));

        var copy = new ConfiguredButtonAction { Action = ButtonAction.Copy };
        Assert.Equal("复制", ButtonActionCatalog.FormatActionSummary(RemoteButton.Home, ButtonTrigger.SingleClick, copy, copy));
        Assert.Equal("复制 (Ctrl+C)", ButtonActionCatalog.FormatActionSummary(RemoteButton.Home, ButtonTrigger.SingleClick, copy, copy, detailed: true));

        var customApp = new ConfiguredButtonAction { Action = ButtonAction.OpenCustomApplication, ApplicationProfileId = "p1" };
        Assert.Equal("MyApp", ButtonActionCatalog.FormatActionSummary(RemoteButton.Home, ButtonTrigger.SingleClick, customApp, customApp, _ => "MyApp"));
    }

    [Theory]
    [InlineData(RemoteModelType.XiaomiRC003)]
    [InlineData(RemoteModelType.T1Remote)]
    public void DirectPassthrough_AvailableOnXiaomiAndT1WithoutSoftwareSpaceCopy(RemoteModelType modelType)
    {
        Assert.Contains(ButtonActionCategory.DirectPassthrough,
            ButtonActionCatalog.GetVisibleCategories(RemoteButton.Ok, ButtonTrigger.SingleClick, modelType));
        Assert.Contains(ButtonAction.DirectPassthrough,
            ButtonActionCatalog.GetPickerActions(new HashSet<PresetApplication>(), ButtonAction.Disabled, RemoteButton.Ok, ButtonTrigger.SingleClick, modelType));
        Assert.Null(ButtonActionCatalog.GetDirectPassthroughBadgeLabel(RemoteButton.Ok, modelType));

        string helpText = ButtonActionCatalog.GetDirectPassthroughHelpText(RemoteButton.Ok, modelType);
        string activeNote = ButtonActionCatalog.GetDirectPassthroughActiveNote(RemoteButton.Ok, modelType);
        Assert.DoesNotContain("空格", helpText);
        Assert.DoesNotContain("VK 0x20", helpText);
        Assert.DoesNotContain("空格", activeNote);
        Assert.DoesNotContain("VK 0x20", activeNote);

        var passthrough = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough };
        Assert.Equal("按键直通",
            ButtonActionCatalog.FormatActionSummary(RemoteButton.Ok, ButtonTrigger.SingleClick, passthrough, passthrough, detailed: false, modelType: modelType));
        Assert.Equal("按键直通",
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
        Assert.Equal(ButtonAction.DirectPassthrough, mappingWithArgs.GetEffectiveAction(ButtonTrigger.LongPress).Action);

        var mappingWithoutArgs = new ButtonMapping
        {
            Button = RemoteButton.YouTube,
            SingleClick = withoutArgs,
            LongPress = new ConfiguredButtonAction { Action = ButtonAction.RepeatSingleClick }
        };
        Assert.Equal(ButtonAction.RepeatSingleClick, mappingWithoutArgs.GetEffectiveAction(ButtonTrigger.LongPress).Action);
    }
}
