// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.ViewModels;
using RemoteBuddy.App.Views.Controls;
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

        // The final remaining mode can also be removed.
        Assert.True(modes.RemoveAt(0));
        Assert.Empty(modes.Entries);
        Assert.Null(modes.Active);
        Assert.Equal(0, modes.ActiveIndex);
        Assert.False(modes.RemoveAt(0));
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
    public void VoiceModeShortcuts_ListDirectAndCycleMappingsAcrossScopes()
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

            // Locked double click and long press under DirectPassthrough must be ignored.
            var existingMode = new ConfiguredButtonAction { Action = ButtonAction.SelectVoiceMode, VoiceModeIndex = 0 };
            var missingMode = new ConfiguredButtonAction { Action = ButtonAction.SelectVoiceMode, VoiceModeIndex = 4 };
            var ok = device.Mappings.Single(m => m.Button == RemoteButton.Ok);
            ok.SetConfiguredAction(ButtonTrigger.LongPress, existingMode);
            var back = device.Mappings.Single(m => m.Button == RemoteButton.Back);
            back.SetConfiguredAction(ButtonTrigger.SingleClick, missingMode);
            var up = device.Mappings.Single(m => m.Button == RemoteButton.Up);
            up.SetConfiguredAction(ButtonTrigger.SingleClick, ConfiguredButtonAction.DirectPassthrough);
            up.SetConfiguredAction(ButtonTrigger.DoubleClick, missingMode.Clone());
            up.SetConfiguredAction(ButtonTrigger.LongPress, new ConfiguredButtonAction { Action = ButtonAction.CycleVoiceInputMode });

            // Per-app overrides should appear under their app scope without duplicating inherited global gestures.
            var app = new ApplicationButtonProfile
            {
                ExecutablePath = @"C:\Apps\Example.exe",
                Overrides =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Back,
                        DoubleClick = new ConfiguredButtonAction { Action = ButtonAction.CycleVoiceInputMode }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Home,
                        LongPress = missingMode.Clone()
                    }
                ]
            };
            device.ApplicationButtonProfiles.Add(app);

            config.Update(cfg =>
            {
                cfg.Devices.Add(device);
                cfg.SelectedDeviceId = device.Id;
            });

            // No mode means only the initial setup hint is visible.
            using var vmEmpty = new IntegrationsViewModel(config, getSelectedDevice: () => device);
            Assert.False(vmEmpty.HasShortcuts);
            Assert.Empty(vmEmpty.VoiceModeShortcuts);
            Assert.Empty(vmEmpty.VoiceModeShortcutItems);

            config.Update(cfg => cfg.VoiceInputModes.Save(new VoiceInputMode
            {
                Tool = TargetInputTool.WeChatInput,
                TriggerMode = VoiceTriggerMode.HoldToTalk,
                Shortcut = "Ctrl+F5"
            }, 0));

            using var vm = new IntegrationsViewModel(config, getSelectedDevice: () => device);
            var expected = new[]
            {
                new VoiceModeShortcut(null, RemoteButton.Home, ButtonTrigger.LongPress, ButtonAction.CycleVoiceInputMode, null),
                new VoiceModeShortcut(null, RemoteButton.Ok, ButtonTrigger.LongPress, ButtonAction.SelectVoiceMode, 0),
                new VoiceModeShortcut(null, RemoteButton.Back, ButtonTrigger.SingleClick, ButtonAction.SelectVoiceMode, 4),
                new VoiceModeShortcut(app, RemoteButton.Back, ButtonTrigger.DoubleClick, ButtonAction.CycleVoiceInputMode, null),
                new VoiceModeShortcut(app, RemoteButton.Home, ButtonTrigger.LongPress, ButtonAction.SelectVoiceMode, 4)
            };
            Assert.True(vm.HasShortcuts);
            Assert.Equal(expected, vm.VoiceModeShortcuts);
            Assert.Single(vm.VoiceModeShortcutRows);
            Assert.Equal(6, vm.VoiceModeShortcutItems.Count);

            var modes = config.Current.VoiceInputModes;
            var globalCycle = vm.VoiceModeShortcuts[0];
            var globalExisting = vm.VoiceModeShortcuts[1];
            var globalMissing = vm.VoiceModeShortcuts[2];
            var appCycle = vm.VoiceModeShortcuts[3];

            foreach (string language in new[] { AppLocalization.ChineseCode, AppLocalization.EnglishCode })
            {
                AppLocalization.SetLanguage(language);
                vm.RefreshLocalization();

                Assert.Equal(AppLocalization.Get("Mapping_AppScope_All"), globalCycle.ScopeTitle);
                Assert.Equal("Example", appCycle.ScopeTitle);
                Assert.Equal(
                    $"{RemoteButtonMetadata.GetDisplayName(RemoteButton.Home)} · {AppLocalization.Get("Trigger_Long")}",
                    globalCycle.DisplayLabel);
                Assert.Equal(AppLocalization.Get("VoiceMode_Shortcuts_Cycle"), globalCycle.GetTargetTitle(modes));
                Assert.Equal(modes.Entries[0].DisplayName, globalExisting.GetTargetTitle(modes));
                Assert.Contains(AppLocalization.Get("VoiceMode_Unavailable"), globalMissing.GetTargetTitle(modes));

                string actionName = AppLocalization.Get("Action_SelectVoiceMode");
                Assert.Equal(actionName,
                    new VoiceModeShortcut(null, RemoteButton.Home, ButtonTrigger.LongPress, ButtonAction.SelectVoiceMode, null)
                        .GetTargetTitle(modes));
                Assert.Equal(actionName,
                    new VoiceModeShortcut(null, RemoteButton.Home, ButtonTrigger.LongPress, ButtonAction.SelectVoiceMode, VoiceInputModes.Limit + 1)
                        .GetTargetTitle(modes));

                Assert.Equal(AppLocalization.Get("VoiceMode_Shortcuts"), vm.VoiceModeShortcutsPrefix);
                Assert.Single(vm.VoiceModeShortcutRows);
                var singleRow = vm.VoiceModeShortcutRows[0];
                Assert.Equal(device.Id, singleRow.DeviceId);
                Assert.Equal(AppLocalization.Get("VoiceMode_Shortcuts"), singleRow.PrefixText);
                var prefixItem = vm.VoiceModeShortcutItems[0];
                Assert.False(prefixItem.IsPill);
                Assert.Equal(AppLocalization.Get("VoiceMode_Shortcuts"), prefixItem.PrefixText);

                var pillItem = vm.VoiceModeShortcutItems[1];
                Assert.True(pillItem.IsPill);
                Assert.Equal(globalCycle.ScopeTitle, pillItem.ScopeTitle);
                Assert.Equal(globalCycle.DisplayLabel, pillItem.GestureLabel);
                Assert.Equal(globalCycle.GetTargetTitle(modes), pillItem.TargetTitle);
                Assert.Equal(globalCycle, pillItem.Shortcut);
            }

            // Two remotes (first configured, second unconfigured) -> two rows, second shows Unconfigured.
            var secondDevice = new RemoteDevice
            {
                Id = "second-remote",
                Name = "Living Room Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };
            // Clear any default voice-mode cycling shortcut so secondDevice starts unconfigured.
            foreach (var mapping in secondDevice.Mappings)
            {
                foreach (var trigger in new[] { ButtonTrigger.SingleClick, ButtonTrigger.DoubleClick, ButtonTrigger.LongPress })
                {
                    if (mapping.GetConfiguredAction(trigger).Action is ButtonAction.CycleVoiceInputMode or ButtonAction.SelectVoiceMode)
                    {
                        mapping.SetConfiguredAction(trigger, new ConfiguredButtonAction { Action = ButtonAction.Disabled });
                    }
                }
            }
            config.Update(cfg => cfg.Devices.Add(secondDevice));
            foreach (string language in new[] { AppLocalization.ChineseCode, AppLocalization.EnglishCode })
            {
                AppLocalization.SetLanguage(language);
                vm.RefreshVoiceModeShortcuts();

                Assert.True(vm.HasShortcuts);
                Assert.Equal(2, vm.VoiceModeShortcutRows.Count);
                string expectedPrefix1 = AppLocalization.Format("VoiceMode_Shortcuts_Remote", device.DisplayName);
                string expectedPrefix2 = AppLocalization.Format("VoiceMode_Shortcuts_Remote", secondDevice.DisplayName);
                Assert.Equal(expectedPrefix1, vm.VoiceModeShortcutsPrefix);
                Assert.Equal(expectedPrefix1, vm.VoiceModeShortcutItems[0].PrefixText);

                Assert.Equal(device.Id, vm.VoiceModeShortcutRows[0].DeviceId);
                Assert.Equal(expectedPrefix1, vm.VoiceModeShortcutRows[0].PrefixText);
                Assert.Equal(expected, vm.VoiceModeShortcutRows[0].Shortcuts);

                Assert.Equal(secondDevice.Id, vm.VoiceModeShortcutRows[1].DeviceId);
                Assert.Equal(expectedPrefix2, vm.VoiceModeShortcutRows[1].PrefixText);
                Assert.Empty(vm.VoiceModeShortcutRows[1].Shortcuts);
                Assert.Equal(2, vm.VoiceModeShortcutRows[1].Items.Count);
                Assert.False(vm.VoiceModeShortcutRows[1].Items[0].IsPill);
                Assert.Equal(expectedPrefix2, vm.VoiceModeShortcutRows[1].Items[0].PrefixText);
                Assert.False(vm.VoiceModeShortcutRows[1].Items[1].IsPill);
                Assert.Equal(AppLocalization.Get("Common_Unconfigured"), vm.VoiceModeShortcutRows[1].Items[1].PrefixText);
            }

            // Two remotes (both configured) -> two rows, each with its own pills; flat list contains both.
            var secondHome = secondDevice.Mappings.Single(m => m.Button == RemoteButton.Home);
            secondHome.SetConfiguredAction(ButtonTrigger.LongPress, new ConfiguredButtonAction { Action = ButtonAction.CycleVoiceInputMode });
            vm.RefreshVoiceModeShortcuts();
            Assert.True(vm.HasShortcuts);
            Assert.Equal(2, vm.VoiceModeShortcutRows.Count);
            Assert.Equal(expected.Length + 1, vm.VoiceModeShortcuts.Count);
            Assert.Single(vm.VoiceModeShortcutRows[1].Shortcuts);
            Assert.Equal(2, vm.VoiceModeShortcutRows[1].Items.Count);
            Assert.True(vm.VoiceModeShortcutRows[1].Items[1].IsPill);
            Assert.Equal(RemoteButton.Home, vm.VoiceModeShortcutRows[1].Items[1].Shortcut?.Button);

            // Two remotes (neither configured) -> HasShortcuts is false and rows are empty.
            foreach (var dev in new[] { device, secondDevice })
            {
                dev.ApplicationButtonProfiles.Clear();
                foreach (var mapping in dev.Mappings)
                {
                    foreach (var trigger in new[] { ButtonTrigger.SingleClick, ButtonTrigger.DoubleClick, ButtonTrigger.LongPress })
                    {
                        if (mapping.GetConfiguredAction(trigger).Action is ButtonAction.CycleVoiceInputMode or ButtonAction.SelectVoiceMode)
                        {
                            mapping.SetConfiguredAction(trigger, new ConfiguredButtonAction { Action = ButtonAction.Disabled });
                        }
                    }
                }
            }
            vm.RefreshVoiceModeShortcuts();
            Assert.False(vm.HasShortcuts);
            Assert.Empty(vm.VoiceModeShortcutRows);
            Assert.Empty(vm.VoiceModeShortcuts);
            Assert.Empty(vm.VoiceModeShortcutItems);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ClampedWrapPanel_ClampsWideChildrenAndWrapsRows()
    {
        Exception? threadEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                var panel = new ClampedWrapPanel { HorizontalSpacing = 6, VerticalSpacing = 8 };
                var wide = new System.Windows.Controls.Border { Width = 260, Height = 20 };
                var second = new System.Windows.Controls.Border { Width = 90, Height = 24 };
                var third = new System.Windows.Controls.Border { Width = 90, Height = 20 };
                panel.Children.Add(wide);
                panel.Children.Add(second);
                panel.Children.Add(third);

                panel.Measure(new System.Windows.Size(200, double.PositiveInfinity));
                Assert.Equal(200, panel.DesiredSize.Width);
                Assert.Equal(20 + 8 + 24, panel.DesiredSize.Height);

                panel.Arrange(new System.Windows.Rect(0, 0, 200, panel.DesiredSize.Height));
                Assert.Equal(new System.Windows.Rect(0, 0, 200, 20),
                    System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(wide));
                Assert.Equal(new System.Windows.Rect(0, 28, 90, 24),
                    System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(second));
                Assert.Equal(new System.Windows.Rect(96, 30, 90, 20),
                    System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(third));
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadEx != null) throw threadEx;
    }
}
