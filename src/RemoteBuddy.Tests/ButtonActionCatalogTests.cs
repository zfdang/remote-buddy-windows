// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public sealed class ButtonActionCatalogTests
{
    [Fact]
    public void VisibleCategories_IncludesDirectPassthroughForInterceptionCapableSingleClickOnly()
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

        foreach (var button in new[] { RemoteButton.Home, RemoteButton.Back, RemoteButton.Menu, RemoteButton.VolumeUp, RemoteButton.YouTube })
        {
            Assert.DoesNotContain(ButtonActionCategory.DirectPassthrough,
                ButtonActionCatalog.GetVisibleCategories(button, ButtonTrigger.SingleClick));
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
    public void PassthroughLabelsReflectTheConfiguredKeyAndResetToDefault()
    {
        var configured = ConfiguredButtonAction.DirectPassthrough;
        configured.PassthroughUsage = 0x28;
        Assert.Equal("Enter · HID 0x28", ButtonActionCatalog.GetDirectPassthroughBadgeLabel(RemoteButton.Ok, configured: configured));
        Assert.Contains("Enter", ButtonActionCatalog.GetDirectPassthroughHelpText(RemoteButton.Ok, configured: configured));
        Assert.Contains("0x28", ButtonActionCatalog.GetDirectPassthroughActiveNote(RemoteButton.Ok, configured: configured));

        configured.PassthroughUsage = 0;
        Assert.Equal("空格 · HID 0x2C", ButtonActionCatalog.GetDirectPassthroughBadgeLabel(RemoteButton.Ok, configured: configured));
    }

    [Fact]
    public void DirectPassthrough_IsConfigurableHidKeyEmissionAcrossFiveButtons()
    {
        Assert.Equal("↑ · HID 0x52", ButtonActionCatalog.GetDirectPassthroughBadgeLabel(RemoteButton.Up));
        Assert.Equal("空格 · HID 0x2C", ButtonActionCatalog.GetDirectPassthroughBadgeLabel(RemoteButton.Ok));
        Assert.Null(ButtonActionCatalog.GetDirectPassthroughBadgeLabel(RemoteButton.Back));

        Assert.Equal((byte)0x2C, ButtonActionCatalog.GetDirectPassthroughKeyUsage(RemoteButton.Ok));
        Assert.Equal((byte)0x52, ButtonActionCatalog.GetDirectPassthroughKeyUsage(RemoteButton.Up));
        Assert.Equal((byte)0x2D, ButtonActionCatalog.ResolveDirectPassthroughKeyUsage(
            RemoteButton.Ok, new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough, PassthroughUsage = 0x2D }));

        Assert.Contains("空格", ButtonActionCatalog.GetDirectPassthroughHelpText(RemoteButton.Ok));
        Assert.Contains("0x2C", ButtonActionCatalog.GetDirectPassthroughHelpText(RemoteButton.Ok));
        Assert.Contains("空格", ButtonActionCatalog.GetDirectPassthroughActiveNote(RemoteButton.Ok));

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
    }

    [Fact]
    public void PickerActions_FiltersPresetApplicationsByInstallationAndPlacesCustomLast()
    {
        var installed = new HashSet<PresetApplication> { PresetApplication.WeChat, PresetApplication.VSCode };
        var actions = ButtonActionCatalog.GetPickerActions(
            installed,
            currentAction: ButtonAction.OpenCursor,
            button: RemoteButton.Ok,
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
        Assert.Equal("未设置", ButtonActionCatalog.FormatActionSummary(RemoteButton.Power, ButtonTrigger.SingleClick, ConfiguredButtonAction.Disabled, ConfiguredButtonAction.Disabled, modelType: RemoteModelType.G10SProBT));
        var systemPower = new ConfiguredButtonAction { Action = ButtonAction.SystemPower };
        Assert.Equal("系统电源（睡眠）", ButtonActionCatalog.FormatActionSummary(RemoteButton.Power, ButtonTrigger.SingleClick, systemPower, systemPower, modelType: RemoteModelType.G10SProBT));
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
        Assert.Equal("空格 · HID 0x2C", ButtonActionCatalog.GetDirectPassthroughBadgeLabel(RemoteButton.Ok, modelType));

        string helpText = ButtonActionCatalog.GetDirectPassthroughHelpText(RemoteButton.Ok, modelType);
        string activeNote = ButtonActionCatalog.GetDirectPassthroughActiveNote(RemoteButton.Ok, modelType);
        Assert.Contains("空格", helpText);
        Assert.Contains("0x2C", helpText);
        Assert.Contains("空格", activeNote);
        Assert.Contains("0x2C", activeNote);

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
        Assert.Equal(ButtonAction.Disabled, mappingWithArgs.GetEffectiveAction(ButtonTrigger.LongPress).Action);

        var mappingWithoutArgs = new ButtonMapping
        {
            Button = RemoteButton.YouTube,
            SingleClick = withoutArgs,
            LongPress = new ConfiguredButtonAction { Action = ButtonAction.RepeatSingleClick }
        };
        Assert.Equal(ButtonAction.RepeatSingleClick, mappingWithoutArgs.GetEffectiveAction(ButtonTrigger.LongPress).Action);
    }

    [Fact]
    public void ShortcutSequenceDelayPolicy_ClampsAndStoresPositiveOnlyForSequence()
    {
        Assert.Equal(0, ShortcutSequenceDelayPolicy.Clamped(null));
        Assert.Equal(0, ShortcutSequenceDelayPolicy.Clamped(-10));
        Assert.Equal(50, ShortcutSequenceDelayPolicy.Clamped(50));
        Assert.Equal(ShortcutSequenceDelayPolicy.MaximumDelayMs, ShortcutSequenceDelayPolicy.Clamped(9_999));

        Assert.Null(ShortcutSequenceDelayPolicy.StoredValue(0, ButtonAction.CustomShortcutSequence));
        Assert.Null(ShortcutSequenceDelayPolicy.StoredValue(-5, ButtonAction.CustomShortcutSequence));
        Assert.Equal(50, ShortcutSequenceDelayPolicy.StoredValue(50, ButtonAction.CustomShortcutSequence));
        Assert.Equal(ShortcutSequenceDelayPolicy.MaximumDelayMs,
            ShortcutSequenceDelayPolicy.StoredValue(9_999, ButtonAction.CustomShortcutSequence));
        Assert.Null(ShortcutSequenceDelayPolicy.StoredValue(50, ButtonAction.CustomShortcut));
    }

    [Fact]
    public void CustomShortcutSequence_CatalogPlacementNormalizationAndSummaries()
    {
        var actions = ButtonActionCatalog.GetPickerActions(
            new HashSet<PresetApplication>(),
            currentAction: ButtonAction.Disabled,
            button: RemoteButton.Ok,
            trigger: ButtonTrigger.SingleClick);
        int singleIdx = actions.ToList().IndexOf(ButtonAction.CustomShortcut);
        int seqIdx = actions.ToList().IndexOf(ButtonAction.CustomShortcutSequence);
        Assert.True(singleIdx >= 0);
        Assert.Equal(singleIdx + 1, seqIdx);
        Assert.Equal(ButtonActionCategory.Custom, ButtonActionCatalog.GetCategory(ButtonAction.CustomShortcutSequence));
        Assert.True(ButtonActionCatalog.UsesShortcut(ButtonAction.CustomShortcutSequence));
        Assert.False(ButtonActionCatalog.CanRepeatOnHold(ButtonAction.CustomShortcutSequence));
        Assert.Equal("1 → 2", ButtonActionCatalog.GetShortcutBadge(ButtonAction.CustomShortcutSequence));
        Assert.Null(ButtonActionCatalog.GetExecutionShortcut(ButtonAction.CustomShortcutSequence));

        var sequence = new ConfiguredButtonAction
        {
            Action = ButtonAction.CustomShortcutSequence,
            Shortcut = "  Ctrl+Shift+D  ",
            SecondaryShortcut = "  RAlt  ",
            SecondaryShortcutDelayMs = 9_999,
            DeliveryMode = ShortcutDeliveryMode.UsbIpKeyboard
        };
        sequence.Normalize();
        Assert.Equal("Ctrl+Shift+D", sequence.Shortcut);
        Assert.Equal("RAlt", sequence.SecondaryShortcut);
        Assert.Equal(ShortcutSequenceDelayPolicy.MaximumDelayMs, sequence.SecondaryShortcutDelayMs);
        Assert.Equal(ShortcutSequenceDelayPolicy.MaximumDelayMs, sequence.EffectiveSecondaryShortcutDelayMs);
        Assert.Equal(ShortcutDeliveryMode.Standard, sequence.DeliveryMode);

        var cloned = sequence.Clone();
        Assert.Equal(sequence, cloned);
        Assert.Equal(sequence.GetHashCode(), cloned.GetHashCode());

        var differentDelay = sequence.Clone();
        differentDelay.SecondaryShortcutDelayMs = 50;
        Assert.NotEqual(sequence, differentDelay);

        var switched = sequence.Clone();
        switched.Action = ButtonAction.Escape;
        switched.Normalize();
        Assert.Null(switched.SecondaryShortcut);
        Assert.Null(switched.SecondaryShortcutDelayMs);
        Assert.Equal(0, switched.EffectiveSecondaryShortcutDelayMs);

        var bothImmediate = new ConfiguredButtonAction
        {
            Action = ButtonAction.CustomShortcutSequence,
            Shortcut = "Ctrl+Shift+D",
            SecondaryShortcut = "RAlt",
            SecondaryShortcutDelayMs = 0
        };
        Assert.Equal("Ctrl+Shift+D → RAlt",
            ButtonActionCatalog.FormatActionSummary(RemoteButton.Ok, ButtonTrigger.SingleClick, bothImmediate, bothImmediate, detailed: true));

        var bothDelayed = new ConfiguredButtonAction
        {
            Action = ButtonAction.CustomShortcutSequence,
            Shortcut = "Ctrl+Shift+D",
            SecondaryShortcut = "RAlt",
            SecondaryShortcutDelayMs = 50
        };
        Assert.Equal("Ctrl+Shift+D → RAlt",
            ButtonActionCatalog.FormatActionSummary(RemoteButton.Ok, ButtonTrigger.SingleClick, bothDelayed, bothDelayed, detailed: false));
        Assert.Equal("Ctrl+Shift+D → 50ms → RAlt",
            ButtonActionCatalog.FormatActionSummary(RemoteButton.Ok, ButtonTrigger.SingleClick, bothDelayed, bothDelayed, detailed: true));

        var onlyFirst = new ConfiguredButtonAction { Action = ButtonAction.CustomShortcutSequence, Shortcut = "Ctrl+C" };
        Assert.Equal("Ctrl+C → ?",
            ButtonActionCatalog.FormatActionSummary(RemoteButton.Ok, ButtonTrigger.SingleClick, onlyFirst, onlyFirst));

        var onlySecond = new ConfiguredButtonAction { Action = ButtonAction.CustomShortcutSequence, SecondaryShortcut = "RAlt" };
        Assert.Equal("? → RAlt",
            ButtonActionCatalog.FormatActionSummary(RemoteButton.Ok, ButtonTrigger.SingleClick, onlySecond, onlySecond));

        var empty = new ConfiguredButtonAction { Action = ButtonAction.CustomShortcutSequence };
        Assert.Equal("未设置快捷键",
            ButtonActionCatalog.FormatActionSummary(RemoteButton.Ok, ButtonTrigger.SingleClick, empty, empty));
    }

    [Fact]
    public void CycleVoiceInputMode_DropsShortcutPayloadAndLocalizesDisplayName()
    {
        string previous = RemoteBuddy.Core.Localization.AppLocalization.LanguageSetting;
        try
        {
            Assert.Equal(ButtonActionCategory.Voice, ButtonActionCatalog.GetCategory(ButtonAction.CycleVoiceInputMode));
            Assert.False(ButtonActionCatalog.UsesShortcut(ButtonAction.CycleVoiceInputMode));
            Assert.False(ButtonActionCatalog.CanRepeatOnHold(ButtonAction.CycleVoiceInputMode));
            Assert.False(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.CycleVoiceInputMode));

            var configured = new ConfiguredButtonAction
            {
                Action = ButtonAction.CycleVoiceInputMode,
                Shortcut = "Ctrl+Win",
                DeliveryMode = ShortcutDeliveryMode.UsbIpKeyboard
            };
            configured.Normalize();
            Assert.Null(configured.Shortcut);
            Assert.Equal(ShortcutDeliveryMode.Standard, configured.DeliveryMode);

            RemoteBuddy.Core.Localization.AppLocalization.SetLanguage(RemoteBuddy.Core.Localization.AppLocalization.ChineseCode);
            Assert.Equal("循环切换语音集成模式", ButtonActionCatalog.GetDisplayName(ButtonAction.CycleVoiceInputMode));
            RemoteBuddy.Core.Localization.AppLocalization.SetLanguage(RemoteBuddy.Core.Localization.AppLocalization.EnglishCode);
            Assert.Equal("Cycle Voice Integration Modes", ButtonActionCatalog.GetDisplayName(ButtonAction.CycleVoiceInputMode));
        }
        finally
        {
            RemoteBuddy.Core.Localization.AppLocalization.SetLanguage(previous);
        }
    }

    [Fact]
    public void ToggleVoice_IsRemovedFromPickerAndNormalizedToDisabledOnLoad()
    {
        var actions = ButtonActionCatalog.GetPickerActions(
            new HashSet<PresetApplication>(),
            currentAction: ButtonAction.ToggleVoice,
            button: RemoteButton.Input,
            trigger: ButtonTrigger.SingleClick);
        Assert.DoesNotContain(ButtonAction.ToggleVoice, actions);
        Assert.False(ButtonActionCatalog.CanRepeatOnHold(ButtonAction.ToggleVoice));
        Assert.False(ButtonActionCatalog.ShowsSuccessFeedback(ButtonAction.ToggleVoice));

        var direct = new ConfiguredButtonAction { Action = ButtonAction.ToggleVoice, Shortcut = "Ctrl+F5" };
        direct.Normalize();
        Assert.Equal(ButtonAction.Disabled, direct.Action);
        Assert.Null(direct.Shortcut);

        string tempDir = Path.Combine(Path.GetTempPath(), $"rb-legacy-toggle-voice-{Guid.NewGuid():N}");
        string configPath = Path.Combine(tempDir, "config.json");
        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(configPath, """
            {
              "Version": 2,
              "Devices": [
                {
                  "Id": "g9",
                  "ModelType": "GoogleG9N9N",
                  "Mappings": [
                    {
                      "Button": "Input",
                      "SingleClick": { "Action": "ToggleVoice" },
                      "DoubleClick": { "Action": "Disabled" },
                      "LongPress": { "Action": "Disabled" }
                    }
                  ],
                  "ApplicationButtonProfiles": [
                    {
                      "Id": "p1",
                      "ExecutablePath": "C:\\Apps\\chrome.exe",
                      "Overrides": [
                        {
                          "Button": "Input",
                          "LongPress": { "Action": "ToggleVoice" }
                        }
                      ]
                    }
                  ]
                }
              ]
            }
            """);

            var config = new ConfigService(configPath);
            Assert.Empty(Directory.GetFiles(tempDir, "*.corrupt.*"));

            var device = Assert.Single(config.Current.Devices);
            var mapping = Assert.Single(device.Mappings);
            Assert.Equal(ButtonAction.Disabled, mapping.SingleClick!.Action);

            var profile = Assert.Single(device.ApplicationButtonProfiles,
                p => p.ExecutablePath.EndsWith("chrome.exe", StringComparison.OrdinalIgnoreCase));
            var ov = Assert.Single(profile.Overrides);
            Assert.Equal(ButtonAction.Disabled, ov.LongPress!.Action);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void FormatActionSummary_AvoidsDuplicatePageAbbreviationAndUsesCompactLabels()
    {
        string previous = RemoteBuddy.Core.Localization.AppLocalization.LanguageSetting;
        try
        {
            var pageUp = new ConfiguredButtonAction { Action = ButtonAction.PageUp };
            var pageDown = new ConfiguredButtonAction { Action = ButtonAction.PageDown };
            var delete = new ConfiguredButtonAction { Action = ButtonAction.DeleteBackward };
            var cycle = new ConfiguredButtonAction { Action = ButtonAction.CycleVoiceInputMode };

            RemoteBuddy.Core.Localization.AppLocalization.SetLanguage(RemoteBuddy.Core.Localization.AppLocalization.ChineseCode);
            Assert.Equal("上一页 (PgUp)", ButtonActionCatalog.FormatActionSummary(RemoteButton.PageUp, ButtonTrigger.SingleClick, pageUp, pageUp, detailed: true));
            Assert.Equal("下一页 (PgDn)", ButtonActionCatalog.FormatActionSummary(RemoteButton.PageDown, ButtonTrigger.SingleClick, pageDown, pageDown, detailed: true));
            Assert.Equal("退格", ButtonActionCatalog.FormatActionSummary(RemoteButton.Delete, ButtonTrigger.SingleClick, delete, delete));
            Assert.Equal("切换语音模式", ButtonActionCatalog.FormatActionSummary(RemoteButton.Mute, ButtonTrigger.LongPress, cycle, cycle));

            RemoteBuddy.Core.Localization.AppLocalization.SetLanguage(RemoteBuddy.Core.Localization.AppLocalization.EnglishCode);
            Assert.Equal("Backspace", ButtonActionCatalog.FormatActionSummary(RemoteButton.Delete, ButtonTrigger.SingleClick, delete, delete));
            Assert.Equal("Cycle Modes", ButtonActionCatalog.FormatActionSummary(RemoteButton.Mute, ButtonTrigger.LongPress, cycle, cycle));
        }
        finally
        {
            RemoteBuddy.Core.Localization.AppLocalization.SetLanguage(previous);
        }
    }
}
