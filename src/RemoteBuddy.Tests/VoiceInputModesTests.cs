// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;
using Xunit;

namespace RemoteBuddy.Tests;

[Collection("AppLocalization")]
public class VoiceInputModesTests
{
    [Fact]
    public void Save_Select_Remove_RespectLimitAndAdvanceSelection()
    {
        var modes = new VoiceInputModes();
        Assert.Null(modes.Active);
        Assert.True(modes.CanAdd);

        // Invalid entries are rejected.
        Assert.False(modes.Save(new VoiceInputMode { Tool = TargetInputTool.WeChatInput, Shortcut = "  " }, 0));
        Assert.Empty(modes.Entries);

        Assert.True(modes.Save(new VoiceInputMode { Tool = TargetInputTool.WeChatInput, Shortcut = "Ctrl+F5", Name = "  微信听写  " }, 0));
        Assert.True(modes.Save(new VoiceInputMode { Tool = TargetInputTool.DoubaoInput, Shortcut = "RAlt", TriggerMode = VoiceTriggerMode.HoldToTalk }, 1));
        Assert.True(modes.Save(new VoiceInputMode { Tool = TargetInputTool.WindowsDictation, Shortcut = "Win+H", TriggerMode = VoiceTriggerMode.ClickToToggle }, 2));
        Assert.True(modes.Save(new VoiceInputMode { Tool = TargetInputTool.Typeless, Shortcut = "Ctrl+Alt+V" }, 3));
        Assert.True(modes.Save(new VoiceInputMode { Tool = TargetInputTool.DoubaoInput, Shortcut = "Ctrl+F8" }, 4));
        Assert.False(modes.CanAdd);
        Assert.False(modes.Save(new VoiceInputMode { Tool = TargetInputTool.Typeless, Shortcut = "Ctrl+Alt+V" }, 5));
        Assert.Equal(5, modes.Entries.Count);
        Assert.True(modes.RemoveAt(4));
        Assert.True(modes.RemoveAt(3));
        Assert.Equal("微信听写", modes.Entries[0].Name);

        // Selecting index 1 and removing index 0 shifts ActiveIndex to keep Doubao active.
        Assert.True(modes.Select(1));
        Assert.Equal(TargetInputTool.DoubaoInput, modes.Active?.Tool);
        Assert.True(modes.RemoveAt(0));
        Assert.Equal(0, modes.ActiveIndex);
        Assert.Equal(TargetInputTool.DoubaoInput, modes.Active?.Tool);

        // Removing the active last item wraps ActiveIndex back to 0.
        Assert.True(modes.Select(1));
        Assert.Equal(TargetInputTool.WindowsDictation, modes.Active?.Tool);
        Assert.True(modes.RemoveAt(1));
        Assert.Equal(0, modes.ActiveIndex);
        Assert.Equal(TargetInputTool.DoubaoInput, modes.Active?.Tool);

        // The final remaining mode cannot be removed.
        Assert.False(modes.RemoveAt(0));
        Assert.Single(modes.Entries);
    }

    [Fact]
    public void DirectVoiceActionUsesOneParameterAndOnlyAppearsWithAvailableModes()
    {
        const ButtonAction action = ButtonAction.SelectVoiceMode;
        for (int count = 0; count <= 5; count++)
        {
            var choices = ButtonActionCatalog.GetPickerActions(
                new HashSet<PresetApplication>(), ButtonAction.Disabled, voiceModeCount: count);
            Assert.Equal(count == 0 ? 0 : 1, choices.Count(a => a == action));
        }
        Assert.Equal(ButtonActionCategory.Voice, ButtonActionCatalog.GetCategory(action));
        Assert.False(ButtonActionCatalog.CanRepeatOnHold(action));
        Assert.False(ButtonActionCatalog.ShowsSuccessFeedback(action));
        var configured = new ConfiguredButtonAction { Action = action, VoiceModeIndex = 4 };
        Assert.Equal(4, configured.Clone().VoiceModeIndex);
        var changed = configured.Clone();
        changed.VoiceModeIndex = 0;
        Assert.NotEqual(configured, changed);
        changed.Action = ButtonAction.CycleVoiceInputMode;
        changed.Normalize();
        Assert.Null(changed.VoiceModeIndex);
        Assert.Contains(AppLocalization.Get("VoiceMode_Unavailable"),
            ButtonActionCatalog.VoiceModeSummary(4, new VoiceInputModes()));
        Assert.Equal(AppLocalization.Get("Action_SelectVoiceMode"),
            ButtonActionCatalog.VoiceModeSummary(null, new VoiceInputModes()));
    }

    [Fact]
    public void Sanitize_PreservesSelectedModeWhenEarlierEntryIsInvalid()
    {
        var modes = new VoiceInputModes
        {
            Entries =
            [
                new VoiceInputMode { Shortcut = " " },
                new VoiceInputMode { Shortcut = "Ctrl+F5" },
                new VoiceInputMode { Shortcut = " Ctrl+F6 ", Name = " Translate " }
            ],
            ActiveIndex = 1
        };

        modes.Sanitize();

        Assert.Equal(2, modes.Entries.Count);
        Assert.Equal("Ctrl+F5", modes.Active?.Shortcut);
        Assert.Equal("Ctrl+F6", modes.Entries[1].Shortcut);
        Assert.Equal("Translate", modes.Entries[1].Name);
    }

    [Fact]
    public void DefaultName_UsesCardTitleWithoutDuplicateShortcutForWindowsDictation()
    {
        string previous = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
            var winMode = new VoiceInputMode
            {
                Tool = TargetInputTool.WindowsDictation,
                TriggerMode = VoiceTriggerMode.ClickToToggle,
                Shortcut = "Win+H"
            };
            Assert.Equal("Windows 语音听写 · Win+H", winMode.DisplayName);

            winMode.Name = "系统听写";
            Assert.Equal("系统听写", winMode.DisplayName);

            winMode.Name = string.Empty;
            AppLocalization.SetLanguage(AppLocalization.EnglishCode);
            Assert.Equal("Windows Voice Typing · Win+H", winMode.DisplayName);
        }
        finally
        {
            AppLocalization.SetLanguage(previous);
        }
    }

    [Theory]
    [InlineData(0, "  ")]
    [InlineData(-1, "RAlt")]
    [InlineData(2, "RAlt")]
    public void InvalidWizardModeDoesNotCommitAnySetupChanges(int index, string shortcut)
    {
        string dir = Directory.CreateTempSubdirectory("rb-invalid-mode-").FullName;
        try
        {
            string path = Path.Combine(dir, "config.json");
            var config = new ConfigService(path);
            Assert.True(config.TrySaveOnboarding(new InputToolConfig { Shortcut = "Ctrl+F5" }, null, null, out _));
            string before = File.ReadAllText(path);

            Assert.False(config.TrySaveOnboarding(
                new InputToolConfig { Tool = TargetInputTool.DoubaoInput, Shortcut = shortcut },
                new RemoteDevice { Id = "new" }, true, out var savedDevice, voiceModeIndex: index));

            Assert.Null(savedDevice);
            Assert.False(config.Current.HasCompletedOnboarding);
            Assert.Empty(config.Current.Devices);
            Assert.Equal("Ctrl+F5", Assert.Single(config.Current.VoiceInputModes.Entries).Shortcut);
            Assert.Equal(before, File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ConfigService_SeedsLegacyCompletedInputTool_AndPreservesActiveAcrossInactiveEdits()
    {
        string dir = Directory.CreateTempSubdirectory("rb-voice-modes-").FullName;
        try
        {
            string path = Path.Combine(dir, "config.json");
            File.WriteAllText(path, """
            {
              "Version": 2,
              "HasCompletedOnboarding": true,
              "InputTool": {
                "Tool": "DoubaoInput",
                "TriggerMode": "HoldToTalk",
                "Shortcut": "RAlt",
                "PreferredAudioInputDevice": "CABLE Output"
              }
            }
            """);

            var config = new ConfigService(path);
            var seeded = Assert.Single(config.Current.VoiceInputModes.Entries);
            Assert.Equal(TargetInputTool.DoubaoInput, seeded.Tool);
            Assert.Equal("RAlt", seeded.Shortcut);
            Assert.Equal(0, config.Current.VoiceInputModes.ActiveIndex);

            // Adding mode 1 must keep mode 0 active and keep InputTool pointing at mode 0.
            Assert.True(config.TrySaveOnboarding(
                new InputToolConfig { Tool = TargetInputTool.WeChatInput, TriggerMode = VoiceTriggerMode.HoldToTalk, Shortcut = "Ctrl+F5" },
                device: null,
                completed: null,
                out _,
                voiceModeIndex: 1,
                voiceModeName: "微信日常"));
            Assert.Equal(2, config.Current.VoiceInputModes.Entries.Count);
            Assert.Equal(0, config.Current.VoiceInputModes.ActiveIndex);
            Assert.Equal(TargetInputTool.DoubaoInput, config.Current.InputTool.Tool);
            Assert.Equal("RAlt", config.Current.InputTool.Shortcut);
            Assert.Equal("微信日常", config.Current.VoiceInputModes.Entries[1].Name);

            // Editing mode 1 with default name clears custom Name to empty while keeping mode 0 active.
            string weChatDefault = VoiceInputMode.DefaultName(TargetInputTool.WeChatInput, "Ctrl+Shift+F5");
            Assert.True(config.TrySaveOnboarding(
                new InputToolConfig { Tool = TargetInputTool.WeChatInput, TriggerMode = VoiceTriggerMode.ClickToToggle, Shortcut = "Ctrl+Shift+F5" },
                device: null,
                completed: null,
                out _,
                voiceModeIndex: 1,
                voiceModeName: weChatDefault));
            Assert.Equal(0, config.Current.VoiceInputModes.ActiveIndex);
            Assert.Equal(string.Empty, config.Current.VoiceInputModes.Entries[1].Name);
            Assert.Equal("Ctrl+Shift+F5", config.Current.VoiceInputModes.Entries[1].Shortcut);

            // Selecting mode 1 persists across reload and updates InputTool.
            Assert.True(config.TrySelectVoiceInputMode(1, out var selected));
            Assert.Equal(TargetInputTool.WeChatInput, selected?.Tool);

            var reloaded = new ConfigService(path);
            Assert.Equal(1, reloaded.Current.VoiceInputModes.ActiveIndex);
            Assert.Equal(TargetInputTool.WeChatInput, reloaded.Current.InputTool.Tool);
            Assert.Equal("Ctrl+Shift+F5", reloaded.Current.InputTool.Shortcut);
            Assert.Equal("CABLE Output", reloaded.Current.InputTool.PreferredAudioInputDevice);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void VoiceModeShortcuts_GroupByScopeAndOpenExactGesture()
    {
        string dir = Directory.CreateTempSubdirectory("rb-cycle-hint-").FullName;
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            string path = Path.Combine(dir, "config.json");
            var config = new ConfigService(path);
            var device = new RemoteDevice
            {
                Id = "g9n9n-test",
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };

            // Base mapping Home long press cycles voice integration modes.
            var home = device.Mappings.Single(m => m.Button == RemoteButton.Home);
            home.SetConfiguredAction(ButtonTrigger.LongPress, new ConfiguredButtonAction { Action = ButtonAction.CycleVoiceInputMode });

            // Locked long press under DirectPassthrough must be ignored.
            var up = device.Mappings.Single(m => m.Button == RemoteButton.Up);
            up.SetConfiguredAction(ButtonTrigger.SingleClick, ConfiguredButtonAction.DirectPassthrough);
            up.SetConfiguredAction(ButtonTrigger.LongPress, new ConfiguredButtonAction { Action = ButtonAction.CycleVoiceInputMode });

            // Per-app override must not appear in the global mode-switch hint.
            device.ApplicationButtonProfiles.Add(new ApplicationButtonProfile
            {
                ExecutablePath = @"C:\Apps\Example.exe",
                Overrides =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Back,
                        DoubleClick = new ConfiguredButtonAction { Action = ButtonAction.CycleVoiceInputMode }
                    }
                ]
            });

            config.Update(cfg =>
            {
                cfg.Devices.Add(device);
                cfg.SelectedDeviceId = device.Id;
            });

            var direct = new ConfiguredButtonAction { Action = ButtonAction.SelectVoiceMode, VoiceModeIndex = 4 };
            var back = device.Mappings.Single(m => m.Button == RemoteButton.Back);
            back.SetConfiguredAction(ButtonTrigger.SingleClick, direct);
            var app = Assert.Single(device.ApplicationButtonProfiles);
            app.Overrides.Add(new ButtonMapping { Button = RemoteButton.Home, LongPress = direct.Clone() });

            // No mode means only the initial setup hint is visible.
            using var vmEmpty = new IntegrationsViewModel(config, getSelectedDevice: () => device);
            Assert.False(vmEmpty.HasShortcuts);

            config.Update(cfg => cfg.VoiceInputModes.Save(new VoiceInputMode
            {
                Tool = TargetInputTool.WeChatInput,
                TriggerMode = VoiceTriggerMode.HoldToTalk,
                Shortcut = "Ctrl+F5"
            }, 0));

            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
            var mapping = new MappingViewModel(config);
            string? page = null;
            using var vm = new IntegrationsViewModel(config, navigate: name => page = name,
                getSelectedDevice: () => device, openMappingShortcut: mapping.OpenVoiceModeShortcut);
            Assert.True(vm.HasShortcuts);
            var global = Assert.IsType<VoiceModeShortcutScope>(vm.GlobalShortcuts);
            Assert.Equal(2, global.Groups.Count);
            Assert.Equal(AppLocalization.Get("VoiceMode_Shortcuts_Cycle"), global.Groups[0].Title);
            var cycle = Assert.Single(global.Groups[0].Shortcuts);
            Assert.Null(cycle.Profile);
            Assert.Equal(RemoteButton.Home, cycle.Button);
            Assert.Equal(ButtonTrigger.LongPress, cycle.Trigger);
            Assert.Equal(
                $"{RemoteButtonMetadata.GetDisplayName(RemoteButton.Home)} · {AppLocalization.Get("Trigger_Long")}",
                cycle.DisplayLabel);
            Assert.Equal(4, Assert.Single(global.Groups[1].Shortcuts).VoiceModeIndex);
            Assert.Contains(AppLocalization.Get("VoiceMode_Unavailable"), global.Groups[1].Title);

            var appScope = Assert.Single(vm.ApplicationShortcuts);
            Assert.Equal(2, appScope.Groups.Count);
            var appCycle = Assert.Single(appScope.Groups[0].Shortcuts);
            Assert.Equal(RemoteButton.Back, appCycle.Button);
            Assert.Single(appScope.Groups[1].Shortcuts); // no duplicate of inherited Back single click
            vm.OpenMappingCommand.Execute(appCycle);
            Assert.Equal("Mapping", page);
            Assert.Same(app, mapping.SelectedApplicationScope?.Profile);
            Assert.Equal(RemoteButton.Back, mapping.EditingButton);
            Assert.Equal(ButtonTrigger.DoubleClick, mapping.EditingTrigger);

            mapping.CloseEditor();
            vm.OpenMappingCommand.Execute(cycle);
            Assert.Null(mapping.SelectedApplicationScope?.Profile);
            Assert.Equal(RemoteButton.Home, mapping.EditingButton);
            Assert.Equal(ButtonTrigger.LongPress, mapping.EditingTrigger);

            AppLocalization.SetLanguage(AppLocalization.EnglishCode);
            vm.RefreshLocalization();
            Assert.Equal(AppLocalization.Get("VoiceMode_Shortcuts_Cycle"), vm.GlobalShortcuts!.Groups[0].Title);
            Assert.Equal(
                $"{RemoteButtonMetadata.GetDisplayName(RemoteButton.Home)} · {AppLocalization.Get("Trigger_Long")}",
                Assert.Single(vm.GlobalShortcuts.Groups[0].Shortcuts).DisplayLabel);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
            Directory.Delete(dir, recursive: true);
        }
    }
}
