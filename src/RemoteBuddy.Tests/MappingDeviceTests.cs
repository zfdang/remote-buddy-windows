// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.App.Views.Controls;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;
using Xunit;

namespace RemoteBuddy.Tests;

public class MappingDeviceTests
{
    [Fact]
    public void XiaomiAndGoogleDefaults_AlignWithMacOSButtonMappings()
    {
        var rc003 = RemoteDevice.CreateDefaultMappings(RemoteModelType.XiaomiRC003);
        Assert.Equal(12, rc003.Count);
        Assert.Equal(ButtonAction.DeleteBackward, rc003.Single(m => m.Button == RemoteButton.Power).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.RepeatSingleClick, rc003.Single(m => m.Button == RemoteButton.Power).GetConfiguredAction(ButtonTrigger.LongPress).Action);
        // Xiaomi HID keys are intercepted by the hook and replayed with their native equivalents.
        Dictionary<RemoteButton, ButtonAction> nativeDefaults = new()
        {
            [RemoteButton.Ok] = ButtonAction.ReturnKey,
            [RemoteButton.Up] = ButtonAction.ArrowUp,
            [RemoteButton.Down] = ButtonAction.ArrowDown,
            [RemoteButton.Left] = ButtonAction.ArrowLeft,
            [RemoteButton.Right] = ButtonAction.ArrowRight
        };
        foreach (var (nativeBtn, expected) in nativeDefaults)
        {
            var mapping = rc003.Single(m => m.Button == nativeBtn);
            Assert.Equal(expected, mapping.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        }
        Assert.Equal(ButtonAction.Escape, rc003.Single(m => m.Button == RemoteButton.Back).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.DeleteLine, rc003.Single(m => m.Button == RemoteButton.Back).GetConfiguredAction(ButtonTrigger.LongPress).Action);
        Assert.Equal(ButtonAction.TaskView, rc003.Single(m => m.Button == RemoteButton.Home).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.ContextMenu, rc003.Single(m => m.Button == RemoteButton.Menu).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.PlayPause, rc003.Single(m => m.Button == RemoteButton.LiveTv).GetConfiguredAction(ButtonTrigger.SingleClick).Action);

        var g9n9n = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N);
        Assert.Equal(14, g9n9n.Count);
        Assert.Equal(ButtonAction.PreviousTrack, g9n9n.Single(m => m.Button == RemoteButton.YouTube).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.NextTrack, g9n9n.Single(m => m.Button == RemoteButton.Netflix).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.PlayPause, g9n9n.Single(m => m.Button == RemoteButton.Input).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.OpenShortcutWheel, g9n9n.Single(m => m.Button == RemoteButton.Ok).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.ReturnKey, g9n9n.Single(m => m.Button == RemoteButton.Ok).GetConfiguredAction(ButtonTrigger.LongPress).Action);
        Assert.Equal(ButtonAction.ReturnKey, g9n9n.Single(m => m.Button == RemoteButton.Mute).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.CommandReturn, g9n9n.Single(m => m.Button == RemoteButton.Mute).GetConfiguredAction(ButtonTrigger.LongPress).Action);
        Assert.Equal(ButtonAction.DeleteLine, g9n9n.Single(m => m.Button == RemoteButton.Back).GetConfiguredAction(ButtonTrigger.LongPress).Action);

        var gy3le = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleGY3LE);
        Assert.Equal(14, gy3le.Count);
        Assert.Equal(ButtonAction.PlayPause, gy3le.Single(m => m.Button == RemoteButton.Custom).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.DeleteLine, gy3le.Single(m => m.Button == RemoteButton.Back).GetConfiguredAction(ButtonTrigger.LongPress).Action);
        Assert.DoesNotContain(gy3le, m => m.Button == RemoteButton.Input);

        var ztka = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleZTKAIR57);
        Assert.Equal(ButtonAction.DeleteLine, ztka.Single(m => m.Button == RemoteButton.Back).GetConfiguredAction(ButtonTrigger.LongPress).Action);
    }

    [Theory]
    [InlineData(RemoteModelType.GoogleG9N9N)]
    [InlineData(RemoteModelType.GoogleGY3LE)]
    public void GoogleDefaults_RepeatDirectionsVolumeAndPower_WhileOkLongPressSendsCommandReturn(RemoteModelType model)
    {
        var mappings = RemoteDevice.CreateDefaultMappings(model);
        var repeatButtons = mappings
            .Where(m => m.GetConfiguredAction(ButtonTrigger.LongPress).Action == ButtonAction.RepeatSingleClick)
            .Select(m => m.Button)
            .Order()
            .ToArray();

        RemoteButton[] expected =
        [
            RemoteButton.Up, RemoteButton.Down, RemoteButton.Left, RemoteButton.Right,
            RemoteButton.Power, RemoteButton.VolumeUp, RemoteButton.VolumeDown
        ];
        Assert.Equal(expected.Order().ToArray(), repeatButtons);
        var expectedOkLongPress = model == RemoteModelType.GoogleG9N9N ? ButtonAction.ReturnKey : ButtonAction.CommandReturn;
        Assert.Equal(expectedOkLongPress, mappings.Single(m => m.Button == RemoteButton.Ok).GetConfiguredAction(ButtonTrigger.LongPress).Action);
        Assert.Equal(ButtonAction.DeleteLine, mappings.Single(m => m.Button == RemoteButton.Back).GetConfiguredAction(ButtonTrigger.LongPress).Action);
    }

    [Theory]
    [InlineData(RemoteModelType.Unknown)]
    [InlineData(RemoteModelType.XiaomiRC001)]
    [InlineData(RemoteModelType.XiaomiRC003)]
    public void XiaomiDefaults_RepeatDirectionsPowerAndVolume_WhileOkReplaysReturnKey(RemoteModelType model)
    {
        var mappings = RemoteDevice.CreateDefaultMappings(model);
        var repeatButtons = mappings
            .Where(m => m.GetConfiguredAction(ButtonTrigger.LongPress).Action == ButtonAction.RepeatSingleClick)
            .Select(m => m.Button)
            .Order()
            .ToArray();

        RemoteButton[] expected =
        [
            RemoteButton.Up, RemoteButton.Down, RemoteButton.Left, RemoteButton.Right,
            RemoteButton.Power, RemoteButton.VolumeUp, RemoteButton.VolumeDown
        ];
        Assert.Equal(expected.Order().ToArray(), repeatButtons);
        Assert.Equal(ButtonAction.ReturnKey, mappings.Single(m => m.Button == RemoteButton.Ok).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.DeleteLine, mappings.Single(m => m.Button == RemoteButton.Back).GetConfiguredAction(ButtonTrigger.LongPress).Action);
    }

    [Fact]
    public void T1RemoteDefaults_CreateExpectedFrontButtons_WithoutInterceptingKeyboard()
    {
        var mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.T1Remote);
        Assert.Equal(7, mappings.Count);

        Assert.Equal(ButtonAction.DeleteBackward, mappings.Single(m => m.Button == RemoteButton.Power).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.Escape, mappings.Single(m => m.Button == RemoteButton.Back).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.DeleteLine, mappings.Single(m => m.Button == RemoteButton.Back).GetConfiguredAction(ButtonTrigger.LongPress).Action);
        Assert.Equal(ButtonAction.TaskView, mappings.Single(m => m.Button == RemoteButton.Home).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.ContextMenu, mappings.Single(m => m.Button == RemoteButton.Menu).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.VolumeUp, mappings.Single(m => m.Button == RemoteButton.VolumeUp).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.VolumeDown, mappings.Single(m => m.Button == RemoteButton.VolumeDown).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.VolumeMute, mappings.Single(m => m.Button == RemoteButton.Mute).GetConfiguredAction(ButtonTrigger.SingleClick).Action);

        Assert.DoesNotContain(mappings, m => m.Button is RemoteButton.Ok or RemoteButton.Up or RemoteButton.Down or RemoteButton.Left or RemoteButton.Right);
    }

    [Fact]
    public void BackLongPressDefault_RestoresToDeleteLine_WhilePreservingExplicitOverride()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-back-hold-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9-back-hold",
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;

            var vm = new MappingViewModel(config);
            Assert.Equal(ButtonAction.DeleteLine, vm.GetConfiguredAction(RemoteButton.Back, ButtonTrigger.LongPress).Action);

            vm.BeginEdit(RemoteButton.Back, ButtonTrigger.LongPress);
            vm.ClearEditingAction();
            Assert.Equal(ButtonAction.Disabled, vm.GetConfiguredAction(RemoteButton.Back, ButtonTrigger.LongPress).Action);

            var reloaded = new ConfigService(path).Current.Devices.Single().Mappings
                .Single(m => m.Button == RemoteButton.Back).GetConfiguredAction(ButtonTrigger.LongPress);
            Assert.Equal(ButtonAction.Disabled, reloaded.Action);

            vm.RestoreDefaultAction();
            Assert.Equal(ButtonAction.DeleteLine, vm.GetConfiguredAction(RemoteButton.Back, ButtonTrigger.LongPress).Action);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void RemoteDevice_ModelFlagsAndVoiceButtonMode_WorkAsExpected()
    {
        var t1 = new RemoteDevice { ModelType = RemoteModelType.T1Remote };
        Assert.True(t1.IsT1);
        Assert.False(t1.IsG9N9N);
        Assert.False(t1.IsXiaomi);

        var g9n9n = new RemoteDevice { ModelType = RemoteModelType.GoogleG9N9N };
        Assert.False(g9n9n.IsT1);
        Assert.True(g9n9n.IsG9N9N);
        Assert.False(g9n9n.IsXiaomi);
        Assert.Equal("/Resources/ChromecastG9N9NPhoto.png", g9n9n.IllustrationSource);

        var gy3le = new RemoteDevice { ModelType = RemoteModelType.GoogleGY3LE };
        Assert.Equal("/Resources/GoogleStreamerGY3LEIllustration.png", gy3le.IllustrationSource);

        Assert.Equal(G9N9NVoiceButtonMode.SmartToggle, g9n9n.VoiceButtonMode);
        Assert.True(g9n9n.IsSmartToggleMode);
        g9n9n.IsHoldToTalkMode = true;
        Assert.Equal(G9N9NVoiceButtonMode.HoldToTalk, g9n9n.VoiceButtonMode);
    }

    [Fact]
    public void MappingGestureEditorsSaveIndependentActionsAndClearAllThree()
    {
        var configPath = Path.Combine(Path.GetTempPath(), $"rb-gestures-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(configPath);
            var device = new RemoteDevice
            {
                Id = "g9n9n",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            var vm = new MappingViewModel(config);
            vm.SelectButton("Up");
            var up = vm.SelectedMapping!;
            up.SingleClick.Action = ButtonAction.CustomShortcut;
            up.SingleClick.Shortcut = "Ctrl+C";
            up.LongPress.Action = ButtonAction.VolumeMute;
            up.DoubleClick.Action = ButtonAction.TextSnippet;
            up.DoubleClick.Text = "你好";

            var reloaded = new ConfigService(configPath).Current.Devices.Single().Mappings.Single(m => m.Button == RemoteButton.Up);
            Assert.Equal(ButtonAction.CustomShortcut, reloaded.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
            Assert.Equal("Ctrl+C", reloaded.GetConfiguredAction(ButtonTrigger.SingleClick).Shortcut);
            Assert.Equal(ButtonAction.VolumeMute, reloaded.GetConfiguredAction(ButtonTrigger.LongPress).Action);
            Assert.Equal("你好", reloaded.GetConfiguredAction(ButtonTrigger.DoubleClick).Text);

            vm.ClearSelectedMapping();
            reloaded = new ConfigService(configPath).Current.Devices.Single().Mappings.Single(m => m.Button == RemoteButton.Up);
            Assert.All(Enum.GetValues<ButtonTrigger>(), trigger =>
                Assert.Equal(ButtonAction.Disabled, reloaded.GetConfiguredAction(trigger).Action));
        }
        finally
        {
            if (File.Exists(configPath)) File.Delete(configPath);
        }
    }

    [Fact]
    public void EditingOneDevicePreservesOtherDeviceAndActiveSelection()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"vib-mapping-{Guid.NewGuid():N}.json"));
        var first = new RemoteDevice { Id = "first", ModelType = RemoteModelType.XiaomiRC003 };
        var second = new RemoteDevice { Id = "second", ModelType = RemoteModelType.XiaomiRC003 };
        config.Current.Devices.AddRange([first, second]);
        config.Current.SelectedDeviceId = first.Id;

        var vm = new MappingViewModel(config) { SelectedDevice = second };
        var home = vm.CurrentMappings.Single(m => m.Button == RemoteButton.Home);
        home.SingleClick.Action = ButtonAction.CustomShortcut;
        home.SingleClick.Shortcut = "F2";
        vm.SelectedDevice = first;
        vm.SelectedDevice = second;
        Assert.Equal("F2", vm.CurrentMappings.Single(m => m.Button == RemoteButton.Home).SingleClick.Shortcut);
        vm.SaveMappings();

        Assert.Equal("F2", second.Mappings.Single(m => m.Button == RemoteButton.Home).GetConfiguredAction(ButtonTrigger.SingleClick).Shortcut);
        Assert.Equal(ButtonAction.TaskView, first.Mappings.Single(m => m.Button == RemoteButton.Home).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(first.Id, config.Current.SelectedDeviceId);
    }

    [Fact]
    public void MappingViewModel_XiaomiOkAndUp_AreInCurrentMappingsAndCanRemapAndPersist()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-xiaomi-remap-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var device = new RemoteDevice { Id = "xiaomi", Name = "XiaomiRC003", ModelType = RemoteModelType.XiaomiRC003 };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            var vm = new MappingViewModel(config);
            Assert.Contains(vm.CurrentMappings, m => m.Button == RemoteButton.Ok);
            Assert.Contains(vm.CurrentMappings, m => m.Button == RemoteButton.Up);
            Assert.Equal("回车", vm.GetActionSummary(RemoteButton.Ok, ButtonTrigger.SingleClick));
            Assert.Equal("未设置", vm.GetActionSummary(RemoteButton.Ok, ButtonTrigger.LongPress));
            Assert.Equal("↑", vm.GetActionSummary(RemoteButton.Up, ButtonTrigger.SingleClick));

            vm.BeginEdit(RemoteButton.Ok, ButtonTrigger.SingleClick);
            Assert.False(vm.IsNativeKeyboardLocked);
            Assert.True(vm.ShowCategoryGrid);
            Assert.Contains(vm.VisibleCategories, c => c.Category == ButtonActionCategory.DirectPassthrough);
            Assert.Contains("空格", vm.DirectPassthroughHelpText);
            Assert.Contains("0x2C", vm.DirectPassthroughHelpText);

            vm.SelectAction(ButtonAction.ReturnKey);
            Assert.Equal(ButtonAction.ReturnKey, vm.GetConfiguredAction(RemoteButton.Ok, ButtonTrigger.SingleClick).Action);

            vm.BeginEdit(RemoteButton.Up, ButtonTrigger.SingleClick);
            vm.SelectAction(ButtonAction.ArrowUp);
            Assert.Equal(ButtonAction.ArrowUp, vm.GetConfiguredAction(RemoteButton.Up, ButtonTrigger.SingleClick).Action);

            var reloaded = new ConfigService(path).Current.Devices.Single();
            Assert.Equal(ButtonAction.ReturnKey, reloaded.Mappings.Single(m => m.Button == RemoteButton.Ok).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
            Assert.Equal(ButtonAction.ArrowUp, reloaded.Mappings.Single(m => m.Button == RemoteButton.Up).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void MappingViewModel_G10SProBTPower_DefaultsToDisabledAndCanBeRemapped()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-g10s-power-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var device = new RemoteDevice { Id = "g10s", Name = "G10_REMOTE", ModelType = RemoteModelType.G10SProBT };
            device.Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.G10SProBT);
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            var vm = new MappingViewModel(config);
            Assert.Equal(ButtonAction.Disabled,
                vm.GetConfiguredAction(RemoteButton.Power, ButtonTrigger.SingleClick).Action);

            vm.BeginEdit(RemoteButton.Power, ButtonTrigger.SingleClick);
            Assert.False(vm.IsNativeKeyboardLocked);
            Assert.True(vm.ShowCategoryGrid);
            Assert.True(vm.CanEditGesture(RemoteButton.Power, ButtonTrigger.DoubleClick));
            Assert.Contains(ButtonAction.SystemPower,
                ButtonActionCatalog.GetPickerActions(new HashSet<PresetApplication>(), ButtonAction.SystemPower));

            vm.SelectAction(ButtonAction.CloseWindow);
            Assert.Equal(ButtonAction.CloseWindow,
                vm.GetConfiguredAction(RemoteButton.Power, ButtonTrigger.SingleClick).Action);

            var reloaded = new ConfigService(path).Current.Devices.Single();
            Assert.Equal(ButtonAction.CloseWindow,
                reloaded.Mappings.Single(m => m.Button == RemoteButton.Power).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void MappingViewModel_T1CurrentMappings_IncludeMenuWithoutOkOrArrows_AndMenuCanRemapAndPersist()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-t1-remap-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var device = new RemoteDevice { Id = "t1", Name = "T1Remote", ModelType = RemoteModelType.T1Remote };
            device.Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.T1Remote);
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            var vm = new MappingViewModel(config);
            RemoteButton[] expectedButtons =
            [
                RemoteButton.Power, RemoteButton.Back, RemoteButton.Home, RemoteButton.Menu,
                RemoteButton.VolumeUp, RemoteButton.VolumeDown, RemoteButton.Mute
            ];
            Assert.Equal(expectedButtons.Order().ToArray(), vm.CurrentMappings.Select(m => m.Button).Order().ToArray());
            Assert.DoesNotContain(vm.CurrentMappings, m => m.Button is RemoteButton.Ok or RemoteButton.Up or RemoteButton.Down or RemoteButton.Left or RemoteButton.Right);

            Assert.Equal(ButtonAction.ContextMenu, vm.GetConfiguredAction(RemoteButton.Menu, ButtonTrigger.SingleClick).Action);
            Assert.True(vm.CanEditGesture(RemoteButton.Menu, ButtonTrigger.LongPress));

            vm.BeginEdit(RemoteButton.Menu, ButtonTrigger.SingleClick);
            Assert.False(vm.IsNativeKeyboardLocked);
            Assert.True(vm.ShowCategoryGrid);
            Assert.DoesNotContain(vm.VisibleCategories, c => c.Category == ButtonActionCategory.DirectPassthrough);

            vm.SelectAction(ButtonAction.OpenCommonPhrases);
            Assert.Equal(ButtonAction.OpenCommonPhrases, vm.GetConfiguredAction(RemoteButton.Menu, ButtonTrigger.SingleClick).Action);

            var reloaded = new ConfigService(path).Current.Devices.Single();
            Assert.Equal(ButtonAction.OpenCommonPhrases, reloaded.Mappings.Single(m => m.Button == RemoteButton.Menu).GetConfiguredAction(ButtonTrigger.SingleClick).Action);

            vm.RestoreDefaultAction();
            var restored = new ConfigService(path).Current.Devices.Single();
            Assert.Equal(ButtonAction.ContextMenu, restored.ResolveButtonMapping(RemoteButton.Menu, null)!.GetEffectiveAction(ButtonTrigger.SingleClick).Action);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void MappingViewModel_InlineEditor_SupportsCategoriesRestoreClearUrlAndCustomApps()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-editor-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice { Id = "g9", Name = "G9N9N", ModelType = RemoteModelType.GoogleG9N9N };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;

            var vm = new MappingViewModel(config);
            vm.SetInstalledApplicationsForTest(new HashSet<PresetApplication> { PresetApplication.RemoteBuddy, PresetApplication.Explorer });

            // Directional SingleClick exposes DirectPassthrough category
            vm.BeginEdit(RemoteButton.Right, ButtonTrigger.SingleClick);
            Assert.True(vm.IsEditorOpen);
            Assert.Contains(vm.VisibleCategories, c => c.Category == ButtonActionCategory.DirectPassthrough);
            vm.SelectCategory(ButtonActionCategory.DirectPassthrough);
            vm.SelectAction(ButtonAction.DirectPassthrough);
            Assert.Equal("按键直通", vm.GetActionSummary(RemoteButton.Right, ButtonTrigger.SingleClick));
            Assert.Equal("按键直通", vm.GetActionSummary(RemoteButton.Right, ButtonTrigger.SingleClick, detailed: true));
            Assert.Equal(1, vm.ActionGridColumns);
            Assert.Equal("→ · HID 0x4F", vm.VisibleActionOptions.Single(o => o.Action == ButtonAction.DirectPassthrough).ShortcutBadge);
            Assert.Contains("0x4F", vm.DirectPassthroughHelpText);

            // Secondary triggers are locked while SingleClick is DirectPassthrough
            Assert.False(vm.CanEditGesture(RemoteButton.Right, ButtonTrigger.DoubleClick));
            Assert.False(vm.CanEditGesture(RemoteButton.Right, ButtonTrigger.LongPress));
            Assert.False(vm.CanSelectDoubleClick);
            Assert.False(vm.CanSelectLongPress);
            vm.BeginEdit(RemoteButton.Right, ButtonTrigger.LongPress);
            Assert.Equal(ButtonTrigger.SingleClick, vm.EditingTrigger);
            Assert.Equal("—", vm.GetActionSummary(RemoteButton.Right, ButtonTrigger.LongPress));
            Assert.Contains("0x4F", vm.DirectPassthroughActiveNote);

            // OK SingleClick exposes unified DirectPassthrough
            vm.BeginEdit(RemoteButton.Ok, ButtonTrigger.SingleClick);
            Assert.Contains(vm.VisibleCategories, c => c.Category == ButtonActionCategory.DirectPassthrough);
            vm.SelectCategory(ButtonActionCategory.DirectPassthrough);
            Assert.Equal(1, vm.ActionGridColumns);
            vm.SelectAction(ButtonAction.DirectPassthrough);
            Assert.Equal("按键直通", vm.GetActionSummary(RemoteButton.Ok, ButtonTrigger.SingleClick));
            Assert.False(vm.CanEditGesture(RemoteButton.Ok, ButtonTrigger.DoubleClick));
            vm.BeginEdit(RemoteButton.Ok, ButtonTrigger.DoubleClick);
            Assert.Equal(ButtonTrigger.SingleClick, vm.EditingTrigger);

            // Switching category restores 3-column grid
            vm.BeginEdit(RemoteButton.Right, ButtonTrigger.SingleClick);
            vm.SelectCategory(ButtonActionCategory.BasicKeys);
            Assert.Equal(3, vm.ActionGridColumns);

            // Restore SingleClick default restores ArrowRight
            vm.RestoreDefaultAction();
            Assert.Equal(ButtonAction.ArrowRight, vm.GetConfiguredAction(RemoteButton.Right, ButtonTrigger.SingleClick).Action);

            // Open URL validation & persistence
            vm.BeginEdit(RemoteButton.YouTube, ButtonTrigger.SingleClick);
            vm.SelectCategory(ButtonActionCategory.Custom);
            vm.SelectAction(ButtonAction.OpenUrl);
            vm.UrlInput = "https://github.com/zfdang";
            Assert.True(vm.IsUrlValid);
            vm.ApplyForm();
            Assert.Equal("github.com", vm.GetActionSummary(RemoteButton.YouTube, ButtonTrigger.SingleClick));

            // Custom Application profile add + delete
            vm.SelectCategory(ButtonActionCategory.Applications);
            vm.SelectAction(ButtonAction.OpenCustomApplication);
            vm.AddCustomApplication(@"C:\Tools\MyEditor.exe");
            Assert.Single(vm.CustomApplications);
            vm.ApplyForm();
            Assert.Equal("MyEditor", vm.GetActionSummary(RemoteButton.YouTube, ButtonTrigger.SingleClick));
            vm.DeleteCustomApplication(vm.CustomApplications[0].Id);
            Assert.Empty(vm.CustomApplications);

            // Clearing any non-disabled trigger sets it to Disabled ("Not Set") and disables the button.
            Assert.True(vm.CanClearEditingAction);
            vm.ClearEditingAction();
            Assert.Equal(ButtonAction.Disabled, vm.GetConfiguredAction(RemoteButton.YouTube, ButtonTrigger.SingleClick).Action);
            Assert.False(vm.CanClearEditingAction);

            // Reset all defaults
            vm.ResetToDefaults();
            Assert.False(vm.IsEditorOpen);
            Assert.Equal(ButtonAction.PreviousTrack, vm.GetConfiguredAction(RemoteButton.YouTube, ButtonTrigger.SingleClick).Action);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MappingViewModel_CommonPhrasesCategory_SplitsPanelAndSnippetIntoTwoGroups()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-phrases-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice { Id = "g9", Name = "G9N9N", ModelType = RemoteModelType.GoogleG9N9N };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;

            var vm = new MappingViewModel(config);
            vm.BeginEdit(RemoteButton.YouTube, ButtonTrigger.SingleClick);
            vm.SelectCategory(ButtonActionCategory.CommonPhrases);

            Assert.True(vm.ShowPhraseActionRow);
            Assert.False(vm.ShowGenericActionGrid);
            Assert.Equal(ButtonAction.OpenCommonPhrases, vm.PhraseOpenOption?.Action);
            Assert.Equal(ButtonAction.TextSnippet, vm.PhraseSnippetOption?.Action);
            Assert.True(vm.HasPhraseOpenOption);
            Assert.True(vm.HasPhraseSnippetOption);

            vm.SelectAction(ButtonAction.OpenCommonPhrases);
            Assert.True(vm.PhraseOpenOption?.IsSelected);
            Assert.False(vm.PhraseSnippetOption?.IsSelected);
            Assert.False(vm.ShowTextSnippetEditor);

            vm.SelectAction(ButtonAction.TextSnippet);
            Assert.True(vm.PhraseSnippetOption?.IsSelected);
            Assert.False(vm.PhraseOpenOption?.IsSelected);
            Assert.True(vm.ShowTextSnippetEditor);

            vm.SelectCategory(ButtonActionCategory.BasicKeys);
            Assert.False(vm.ShowPhraseActionRow);
            Assert.True(vm.ShowGenericActionGrid);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MappingViewModel_ShortcutWheelEditor_EditsSlotsAndKeepsBrowserUsable()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-wheel-editor-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9",
                Name = "G9N9N",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;

            var vm = new MappingViewModel(config);
            vm.OpenShortcutWheelEditor();

            Assert.True(vm.IsEditorOpen);
            Assert.True(vm.IsShortcutWheelEditing);
            Assert.True(vm.ShowShortcutWheelEditor);
            Assert.False(vm.ShowDetailHeader);
            Assert.Equal(RemoteButton.Up, vm.EditingWheelButton);
            Assert.Equal(ShortcutWheel.Buttons(dev.ModelType), vm.WheelButtons);
            Assert.Equal(ButtonAction.VolumeUp, vm.EditingConfiguredAction.Action);
            Assert.Contains(AppLocalization.Get("Wheel_VolumeUp"), vm.RestoreSummary);
            Assert.DoesNotContain("Vol+", vm.RestoreSummary);
            Assert.True(vm.ShowBrowser);
            Assert.False(vm.ShowDisabled);

            // Bottom-left wheel slot RestoreSummary matches wheel label ("Common Phrases" / "常用语").
            vm.OpenShortcutWheelSlot(RemoteButton.YouTube);
            Assert.Contains(AppLocalization.Get("Mapping_EditPhrases"), vm.RestoreSummary);
            Assert.DoesNotContain(AppLocalization.Get("Action_OpenCommonPhrases"), vm.RestoreSummary);
            vm.OpenShortcutWheelSlot(RemoteButton.Up);

            // Selecting an action persists a wheel override on the device.
            vm.SelectAction(ButtonAction.Copy);
            Assert.Equal(ButtonAction.Copy, dev.GetWheelAction(RemoteButton.Up).Action);
            Assert.NotNull(dev.WheelOverrides);
            Assert.Equal(ButtonAction.Copy, vm.GetConfiguredAction(RemoteButton.Up, ButtonTrigger.SingleClick).Action);

            // The wheel's own action and passthrough cannot be assigned to a slot.
            vm.SelectAction(ButtonAction.OpenShortcutWheel);
            Assert.Equal(ButtonAction.Copy, dev.GetWheelAction(RemoteButton.Up).Action);

            // Switching slots selects the matching section but leaves the browser visible.
            vm.OpenShortcutWheelSlot(RemoteButton.Mute);
            Assert.Equal(RemoteButton.Mute, vm.EditingWheelButton);
            Assert.Equal(ButtonAction.AppSwitcher, vm.EditingConfiguredAction.Action);

            // Center OK is editable, shows Shortcut Wheel in FormSummary, stays usable when cleared from Links, and restores to its default URL.
            vm.OpenShortcutWheelSlot(RemoteButton.Ok);
            Assert.Equal(RemoteButton.Ok, vm.EditingWheelButton);
            Assert.Equal(ButtonAction.OpenUrl, vm.EditingConfiguredAction.Action);
            Assert.Equal(ShortcutWheel.DefaultCenterUrl, vm.EditingConfiguredAction.Url);
            Assert.Equal(ButtonActionCategory.Links, vm.SelectedCategory);
            Assert.True(vm.ShowOpenUrlEditor);
            vm.UrlInput = "https://example.com/";
            Assert.Contains(AppLocalization.Get("Wheel_Title"), vm.FormSummary);
            Assert.DoesNotContain(AppLocalization.Get("Trigger_Single"), vm.FormSummary);
            vm.CancelForm();
            vm.ClearEditingAction();
            Assert.Equal(ButtonAction.Disabled, dev.GetWheelAction(RemoteButton.Ok).Action);
            Assert.Equal(ButtonActionCategory.BasicKeys, vm.SelectedCategory);
            Assert.True(vm.ShowGenericActionGrid);
            Assert.True(vm.ShowBrowser);
            Assert.False(vm.ShowOpenUrlEditor);
            Assert.True(vm.CanRestoreEditingDefault);
            vm.RestoreDefaultAction();
            Assert.Equal(ButtonAction.OpenUrl, dev.GetWheelAction(RemoteButton.Ok).Action);
            Assert.Equal(ShortcutWheel.DefaultCenterUrl, dev.GetWheelAction(RemoteButton.Ok).Url);
            vm.SelectAction(ButtonAction.Paste);
            Assert.Equal(ButtonAction.Paste, dev.GetWheelAction(RemoteButton.Ok).Action);
            vm.ClearEditingAction();
            Assert.Equal(ButtonAction.Disabled, dev.GetWheelAction(RemoteButton.Ok).Action);
            Assert.True(vm.CanRestoreEditingDefault);
            vm.RestoreDefaultAction();
            Assert.Equal(ButtonAction.OpenUrl, dev.GetWheelAction(RemoteButton.Ok).Action);
            Assert.Equal(ShortcutWheel.DefaultCenterUrl, dev.GetWheelAction(RemoteButton.Ok).Url);
            Assert.Single(dev.WheelOverrides!);

            // Clearing a ring slot to Disabled keeps the action browser available.
            vm.OpenShortcutWheelSlot(RemoteButton.Mute);
            vm.ClearEditingAction();
            Assert.Equal(ButtonAction.Disabled, dev.GetWheelAction(RemoteButton.Mute).Action);
            Assert.False(vm.ShowDisabled);
            Assert.True(vm.ShowBrowser);

            // Restoring the default removes the override instead of persisting it.
            Assert.True(vm.CanRestoreEditingDefault);
            vm.RestoreDefaultAction();
            Assert.Equal(ButtonAction.AppSwitcher, dev.GetWheelAction(RemoteButton.Mute).Action);
            Assert.Single(dev.WheelOverrides!);

            // The wheel's own action is hidden in the Common Phrases row while editing the wheel.
            vm.SelectCategory(ButtonActionCategory.CommonPhrases);
            Assert.False(vm.HasPhraseWheelOption);

            vm.CloseEditor();
            Assert.False(vm.IsShortcutWheelEditing);
            Assert.False(vm.IsEditorOpen);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void WheelDraftChecksLiveSlotAndPromptsOnceWhenLeaving()
    {
        var directory = Directory.CreateTempSubdirectory("rb-wheel-edit-");
        try
        {
            var config = new ConfigService(Path.Combine(directory.FullName, "settings.json"));
            var dev = new RemoteDevice
            {
                Id = "g9", Name = "G9N9N", ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;
            var vm = new MappingViewModel(config);
            vm.OpenShortcutWheelEditor();
            vm.SelectAction(ButtonAction.OpenUrl);
            vm.UrlInput = "https://example.org/";
            Assert.True(vm.CanApplyForm);
            dev.SetWheelAction(RemoteButton.Up, new ConfiguredButtonAction { Action = ButtonAction.Copy });
            Assert.False(vm.CanApplyForm);
            vm.ApplyForm();
            Assert.Equal(ButtonAction.Copy, dev.GetWheelAction(RemoteButton.Up).Action);
            Assert.True(vm.HasFieldChanges);

            int prompts = 0;
            vm.ConfirmDiscard = () => ++prompts == 1;
            vm.OpenShortcutWheelSlot(RemoteButton.Down);
            Assert.Equal(1, prompts);
            Assert.Equal(RemoteButton.Down, vm.EditingWheelButton);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void MappingViewModel_ShortcutWheelEditor_DeleteOtherCustomAppPreservesUnsavedDraft()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-wheel-app-draft-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var appA = new CustomApplicationProfile
            {
                Id = "app-a",
                DisplayName = "App A",
                ExecutablePath = @"C:\Apps\AppA.exe"
            };
            var appB = new CustomApplicationProfile
            {
                Id = "app-b",
                DisplayName = "App B",
                ExecutablePath = @"C:\Apps\AppB.exe"
            };
            config.Current.CustomApplications.Add(appA);
            config.Current.CustomApplications.Add(appB);

            var dev = new RemoteDevice
            {
                Id = "g9",
                Name = "G9N9N",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;

            var vm = new MappingViewModel(config);
            vm.SetCustomApplicationInstalledResolverForTest(_ => true);
            vm.OpenShortcutWheelEditor();
            vm.SelectAction(ButtonAction.OpenCustomApplication);
            vm.SelectCustomApplication(appB.Id);

            Assert.True(vm.ShowFormFooter);
            Assert.Equal(appB.Id, vm.EditingConfiguredAction.ApplicationProfileId);

            vm.DeleteCustomApplication(appA.Id);

            Assert.True(vm.IsShortcutWheelEditing);
            Assert.True(vm.ShowFormFooter);
            Assert.Equal(ButtonAction.OpenCustomApplication, vm.EditingConfiguredAction.Action);
            Assert.Equal(appB.Id, vm.EditingConfiguredAction.ApplicationProfileId);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CustomApplicationSelectionPersistsStablePackagedIdentity(bool existingPathOnlyProfile)
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-packaged-app-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var device = new RemoteDevice { ModelType = RemoteModelType.GoogleG9N9N };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            var vm = new MappingViewModel(config);
            vm.BeginEdit(RemoteButton.YouTube, ButtonTrigger.SingleClick);
            const string id = "Vendor.Editor_abcd123456789!Editor";
            const string executable = @"C:\Program Files\WindowsApps\Vendor.Editor_1.0.0.0_x64__abcd123456789\Editor.exe";
            if (existingPathOnlyProfile)
            {
                vm.AddCustomApplication(executable, catalogName: "Example Editor");
                vm.ApplyForm();
            }
            var original = config.Current.CustomApplications.SingleOrDefault();
            vm.SelectedCustomApplicationCandidate = new InstalledApplication("Example Editor", executable,
                "MSIX", "Vendor.Editor_abcd123456789", id);
            vm.AddSelectedCustomApplicationCommand.Execute(null);

            Assert.Null(original?.ApplicationUserModelId);
            Assert.True(vm.CanApplyForm);
            vm.CancelForm();
            Assert.Null(original?.ApplicationUserModelId);
            Assert.Same(original, config.Current.CustomApplications.SingleOrDefault());
            vm.AddSelectedCustomApplicationCommand.Execute(null);
            vm.ApplyForm();
            var first = Assert.Single(config.Current.CustomApplications);
            if (original != null) Assert.Same(original, first);
            Assert.Equal(id, first.ApplicationUserModelId);
            Assert.Equal("Example Editor", first.DisplayName);
            Assert.Equal(id, Assert.Single(new ConfigService(path).Current.CustomApplications).ApplicationUserModelId);

            vm.SelectedCustomApplicationCandidate = vm.SelectedCustomApplicationCandidate with
            {
                ExecutablePath = @"C:\Program Files\WindowsApps\Vendor.Editor_2.0.0.0_x64__abcd123456789\Editor.exe"
            };
            vm.AddSelectedCustomApplicationCommand.Execute(null);
            Assert.Same(first, Assert.Single(config.Current.CustomApplications));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void SelectingCustomShortcut_AndCancellingPicker_PreservesExistingMappingInMemoryAndDisk()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-cancel-shortcut-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "mi",
                Name = "MI RC",
                ModelType = RemoteModelType.XiaomiRC003,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.XiaomiRC003)
            };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;
            config.Save();

            var vm = new MappingViewModel(config);
            int pickerRequests = 0;
            vm.RequestOpenShortcutPicker += (_, _, _) => pickerRequests++;

            vm.BeginEdit(RemoteButton.Back, ButtonTrigger.SingleClick);
            Assert.Equal(ButtonAction.Escape, vm.GetConfiguredAction(RemoteButton.Back, ButtonTrigger.SingleClick).Action);

            // Show the inline form first. Cancelling the explicit picker must leave the original binding intact.
            vm.SelectAction(ButtonAction.CustomShortcut);
            Assert.True(vm.ShowCustomShortcutEditor);
            Assert.Equal(0, pickerRequests);
            vm.OpenShortcutPicker();
            Assert.Equal(1, pickerRequests);
            Assert.Equal(ButtonAction.Escape, vm.GetConfiguredAction(RemoteButton.Back, ButtonTrigger.SingleClick).Action);

            var reloaded = new ConfigService(path).Current.Devices.Single().Mappings
                .Single(m => m.Button == RemoteButton.Back).GetConfiguredAction(ButtonTrigger.SingleClick);
            Assert.Equal(ButtonAction.Escape, reloaded.Action);
            Assert.Null(reloaded.Shortcut);

            // Confirming a valid shortcut updates and persists CustomShortcut
            vm.ApplyCustomShortcut("Ctrl+K");
            Assert.Equal(ButtonAction.Escape, vm.GetConfiguredAction(RemoteButton.Back, ButtonTrigger.SingleClick).Action);
            vm.ApplyForm();
            var updated = new ConfigService(path).Current.Devices.Single().Mappings
                .Single(m => m.Button == RemoteButton.Back).GetConfiguredAction(ButtonTrigger.SingleClick);
            Assert.Equal(ButtonAction.CustomShortcut, updated.Action);
            Assert.Equal("Ctrl+K", updated.Shortcut);

            vm.SelectAction(ButtonAction.CycleVoiceInputMode);
            Assert.Equal(1, pickerRequests);
            Assert.False(vm.ShowCustomShortcutEditor);
            var cycleAction = new ConfigService(path).Current.Devices.Single().Mappings
                .Single(m => m.Button == RemoteButton.Back).GetConfiguredAction(ButtonTrigger.SingleClick);
            Assert.Equal(ButtonAction.CycleVoiceInputMode, cycleAction.Action);
            Assert.Null(cycleAction.Shortcut);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MappingGesture_DisplaySummaryAndStatus_ReflectsConfiguration()
    {
        var mapping = new ButtonMapping { Button = RemoteButton.Up };
        var item = new MappingItemViewModel(mapping);

        Assert.Equal("未设置", item.SingleClickSummary);
        Assert.Equal("未设置", item.LongPressSummary);
        Assert.Equal("未设置", item.DoubleClickSummary);
        Assert.False(item.SingleClick.IsConfigured);

        item.SingleClick.Action = ButtonAction.CustomShortcut;
        item.SingleClick.Shortcut = "Ctrl+C";
        Assert.Equal("Ctrl+C", item.SingleClickSummary);
        Assert.True(item.SingleClick.IsConfigured);

        item.LongPress.Action = ButtonAction.RepeatSingleClick;
        Assert.Equal("持续连发", item.LongPressSummary);
        Assert.True(item.LongPress.IsConfigured);

        item.DoubleClick.Action = ButtonAction.PlayPause;
        Assert.Equal("播放 / 暂停", item.DoubleClickSummary);
        Assert.True(item.DoubleClick.IsConfigured);

        item.Clear();
        Assert.Equal("未设置", item.SingleClickSummary);
        Assert.Equal("未设置", item.LongPressSummary);
        Assert.Equal("未设置", item.DoubleClickSummary);
    }

    [Fact]
    public void InvalidShortcut_SetsValidationErrorWithoutPersisting_AndValidShortcutClearsError()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vib-val-shortcut-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice { Id = "g9", Name = "G9N9N", ModelType = RemoteModelType.GoogleG9N9N };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;

            var vm = new MappingViewModel(config);
            vm.SelectButton("Home");
            var gesture = vm.SelectedMapping!.SingleClick;
            gesture.Action = ButtonAction.CustomShortcut;
            gesture.Shortcut = "Win+Tab";

            gesture.Shortcut = "NotAValidKey!!!";
            Assert.True(gesture.HasShortcutError);
            Assert.Equal("Win+Tab", dev.Mappings.Single(m => m.Button == RemoteButton.Home).GetConfiguredAction(ButtonTrigger.SingleClick).Shortcut);

            gesture.Shortcut = "Ctrl+,";
            Assert.False(gesture.HasShortcutError);
            Assert.Equal("Ctrl+,", dev.Mappings.Single(m => m.Button == RemoteButton.Home).GetConfiguredAction(ButtonTrigger.SingleClick).Shortcut);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ContinuousRepeatWithoutSingleClick_SetsWarning_WhileStayingConfigured()
    {
        var mapping = new ButtonMapping { Button = RemoteButton.Up };
        var item = new MappingItemViewModel(mapping);
        item.SingleClick.Action = ButtonAction.OpenUrl;

        Assert.False(item.LongPress.ShowRepeatNeedsClickWarning);
        item.LongPress.Action = ButtonAction.RepeatSingleClick;

        Assert.True(item.LongPress.ShowRepeatNeedsClickWarning);
        Assert.True(item.LongPress.IsConfigured);
        Assert.Equal("持续连发", item.LongPressSummary);

        item.SingleClick.Action = ButtonAction.ArrowUp;
        Assert.False(item.LongPress.ShowRepeatNeedsClickWarning);
    }

    [Fact]
    public void EmptyConfig_SetsHasDevicesFalseAndIsXiaomiFalse()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"vib-empty-{Guid.NewGuid():N}.json"));
        var vm = new MappingViewModel(config);

        Assert.False(vm.HasDevices);
        Assert.Null(vm.SelectedDevice);
        Assert.False(vm.IsXiaomi);
        Assert.False(vm.IsG9N9N);
        Assert.False(vm.IsT1);
    }

    [Fact]
    public void Gy3leLayoutFlags_AndCustomButton_ConfiguredDistinctlyFromG9N9N()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"vib-gy3le-{Guid.NewGuid():N}.json"));
        var gy3le = new RemoteDevice { Id = "gy", Name = "Google TV Streamer", ModelType = RemoteModelType.GoogleGY3LE };
        config.Current.Devices.Add(gy3le);
        config.Current.SelectedDeviceId = gy3le.Id;

        Assert.True(gy3le.IsG9N9N);
        Assert.True(gy3le.IsGY3LELayout);
        Assert.False(gy3le.IsG9N9NLayout);

        var vm = new MappingViewModel(config);
        Assert.True(vm.IsG9N9N);
        Assert.True(vm.IsGY3LELayout);
        Assert.False(vm.IsG9N9NLayout);

        var custom = Assert.Single(vm.CurrentMappings, m => m.Button == RemoteButton.Custom);
        Assert.Equal("自定义键 (★)", custom.ButtonName);
    }

    [Fact]
    public void ZtkaIr57UsesG9N9NLayoutAndInputButton()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"vib-ztka-{Guid.NewGuid():N}.json"));
        var ztka = new RemoteDevice { Id = "ztka", Name = "Google TV Remote", ModelType = RemoteModelType.GoogleZTKAIR57 };
        config.Current.Devices.Add(ztka);
        config.Current.SelectedDeviceId = ztka.Id;

        Assert.True(ztka.IsG9N9N);
        Assert.True(ztka.IsG9N9NLayout);
        Assert.False(ztka.IsGY3LELayout);
        Assert.False(ztka.IsXiaomi);

        var vm = new MappingViewModel(config);
        Assert.True(vm.IsG9N9N);
        Assert.True(vm.IsG9N9NLayout);
        Assert.False(vm.IsGY3LELayout);
        Assert.False(vm.IsXiaomi);
        Assert.Contains(vm.CurrentMappings, m => m.Button == RemoteButton.Input);
        Assert.DoesNotContain(vm.CurrentMappings, m => m.Button == RemoteButton.Custom);
    }

    [Fact]
    public void SyncDevicesCollection_DoesNotDuplicateWhenComboBoxClearsSelectionOnCollectionChange()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vib-reentrant-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var g9 = new RemoteDevice { Id = "4754514C6FCC", Name = "Chromecast Remote", BluetoothAddress = 0x4754514C6FCC, ModelType = RemoteModelType.GoogleG9N9N };
            var mi = new RemoteDevice { Id = "C05D39F86E0C", Name = "MI RC", BluetoothAddress = 0xC05D39F86E0C, ModelType = RemoteModelType.XiaomiRC003 };
            config.UpsertDevice(g9);
            config.UpsertDevice(mi);

            using var devicesVm = new DevicesViewModel(config, new MinimalBluetoothManager());
            var mappingVm = new MappingViewModel(config);

            ((INotifyCollectionChanged)mappingVm.Devices).CollectionChanged += (_, args) =>
            {
                if (args.Action is NotifyCollectionChangedAction.Reset or NotifyCollectionChangedAction.Remove)
                {
                    mappingVm.SelectedDevice = null;
                }
            };

            mappingVm.LoadMappings();
            mappingVm.SyncWithDevices();
            Assert.Equal(2, mappingVm.Devices.Count);

            devicesVm.RemoveDevice(g9);
            mappingVm.SyncWithDevices();
            Assert.Single(mappingVm.Devices);

            config.UpsertDevice(new RemoteDevice
            {
                Id = "bt_4754514C6FCC",
                Name = "Chromecast Remote",
                BluetoothAddress = 0x4754514C6FCC,
                ModelType = RemoteModelType.GoogleG9N9N
            });
            mappingVm.SyncWithDevices();
            mappingVm.LoadMappings();

            Assert.Equal(2, mappingVm.Devices.Count);
            Assert.Equal(2, mappingVm.Devices.Select(d => d.BluetoothAddress).Distinct().Count());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void SyncWithDevices_DeduplicatesByPhysicalBluetoothAddress()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"vib-dedup-map-{Guid.NewGuid():N}.json"));
        config.Current.Devices.Add(new RemoteDevice
        {
            Id = "id-one",
            Name = "Chromecast A",
            BluetoothAddress = 0x4754514C6FCC,
            ModelType = RemoteModelType.GoogleG9N9N
        });
        config.Current.Devices.Add(new RemoteDevice
        {
            Id = "id-two",
            Name = "Chromecast B",
            BluetoothAddress = 0x4754514C6FCC,
            ModelType = RemoteModelType.GoogleG9N9N
        });

        var vm = new MappingViewModel(config);
        vm.SyncWithDevices();

        Assert.Single(vm.Devices);
        Assert.Equal(0x4754514C6FCCUL, vm.Devices[0].BluetoothAddress);
    }

    private sealed class MinimalBluetoothManager : IBluetoothManager
    {
        public bool IsScanning => false;
        public bool IsConnected => false;
        public bool IsReady => false;
        public bool IsStreaming => false;
        public float CurrentGain { get; set; } = RemoteDevice.DefaultMicrophoneGain;
        public BluetoothSessionState SessionState => BluetoothSessionState.Idle;
        public string ConnectedDeviceName => string.Empty;
        public ulong ConnectedDeviceAddress => 0;
        public Guid? ConnectedDeviceContainerId => null;
        public RemoteDeviceInformation? ConnectedDeviceInformation => null;
        public G9N9NVoiceButtonMode VoiceButtonMode { get; set; } = G9N9NVoiceButtonMode.SmartToggle;

        public event Action<RemoteDevice>? DeviceDiscovered { add { } remove { } }
        public event Action<ulong, bool, string>? ConnectionStatusChanged { add { } remove { } }
        public event Action<ulong>? ConnectedDeviceInformationChanged { add { } remove { } }
        public event Action<ulong, float>? AudioLevelChanged { add { } remove { } }
        public event Action<ulong>? VoiceButtonPressed { add { } remove { } }
        public event Action<ulong>? VoiceSessionStarted { add { } remove { } }
        public event Action<ulong>? VoiceSessionEnded { add { } remove { } }

        public void StartScanning() { }
        public void StopScanning() { }
        public Task DiscoverPairedRemotesAsync() => Task.CompletedTask;
        public void StartScan() { }
        public void StopScan() { }
        public Task<bool> ConnectAsync(ulong bluetoothAddress) => Task.FromResult(false);
        public void Disconnect() { }
        public Task<bool> StartVoiceSessionAsync() => Task.FromResult(false);
        public Task<bool> StopVoiceSessionAsync() => Task.FromResult(false);
        public void Dispose() { }
    }
    [Fact]
    public void AddApplicationMapping_RefreshesApplicationScopes()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-scope-{Guid.NewGuid():N}.json"));
        var device = new RemoteDevice
        {
            Id = "g9",
            ModelType = RemoteModelType.GoogleG9N9N,
            Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
        };
        config.Current.Devices.Add(device);
        config.Current.SelectedDeviceId = device.Id;

        var vm = new MappingViewModel(config);
        Assert.Single(vm.ApplicationScopes);

        vm.AddApplicationMapping(@"C://Program Files//Google//Chrome//Application//chrome.exe");

        Assert.Equal(2, vm.ApplicationScopes.Count);
        Assert.Equal("chrome", vm.ApplicationScopes[1].Label);
        Assert.True(vm.IsApplicationMapping);
        Assert.Equal("chrome", vm.SelectedApplicationScope?.Label);
    }
    [Fact]
    public void AddApplicationMapping_AfterWizardResave_RefreshesApplicationScopes()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-scope-wizard-{Guid.NewGuid():N}.json"));
        var device = new RemoteDevice
        {
            Id = "4754514CA28D",
            BluetoothAddress = 78427466801805,
            Name = "Chromecast Remote",
            ModelType = RemoteModelType.GoogleG9N9N,
            Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
        };
        config.Current.Devices.Add(device);
        config.Current.SelectedDeviceId = device.Id;

        var vm = new MappingViewModel(config);

        // Simulate the wizard reconnecting with a freshly discovered device object.
        var wizardDevice = new RemoteDevice
        {
            Id = device.Id,
            BluetoothAddress = device.BluetoothAddress,
            Name = device.Name,
            ModelType = device.ModelType
        };
        Assert.True(config.TrySaveOnboarding(null, wizardDevice, true, out var saved));
        vm.SyncSelectedDeviceWithConfig();

        vm.AddApplicationMapping(@"C://Program Files//Google//Chrome//Application//chrome.exe");

        Assert.Equal(3, vm.ApplicationScopes.Count);
        Assert.Contains(vm.ApplicationScopes, s => s.Label == "chrome");
        Assert.Contains(vm.ApplicationScopes, s => s.Label == "msedge");
        Assert.Equal("chrome", vm.SelectedApplicationScope?.Label);
    }

    [Fact]
    public void Gy3leLayout_MatchesProcessedPhotoAspectRatioAndHasNonOverlappingCards()
    {
        string pngPath = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "RemoteBuddy.App", "Resources", "GoogleStreamerGY3LEIllustration.png");
        Assert.True(File.Exists(pngPath), $"Expected GY3LE illustration at {pngPath}");
        byte[] header = new byte[24];
        using (var fs = File.OpenRead(pngPath))
        {
            Assert.Equal(24, fs.Read(header, 0, 24));
        }
        int width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(16, 4));
        int height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(20, 4));
        Assert.Equal(460, width);
        Assert.Equal(1380, height);

        var remoteSize = RemoteBuddy.App.Views.Controls.RemoteMappingLayout.GetRemoteSize(RemoteModelType.GoogleGY3LE);
        double canvasHeight = RemoteBuddy.App.Views.Controls.RemoteMappingLayout.GetCanvasHeight(RemoteModelType.GoogleGY3LE);
        Assert.True(Math.Abs((double)height / width - remoteSize.Height / remoteSize.Width) < 0.001);
        Assert.True(remoteSize.Height < canvasHeight);

        var placements = RemoteBuddy.App.Views.Controls.RemoteMappingLayout.Gy3lePlacements;
        Assert.Equal(14, placements.Count);
        Assert.Equal(14, placements.Select(p => p.Button).Distinct().Count());
        var voice = RemoteBuddy.App.Views.Controls.RemoteMappingLayout.GetVoicePlacement(RemoteModelType.GoogleGY3LE);
        Assert.Equal(RemoteBuddy.App.Views.Controls.RemoteMappingSide.Left, voice.Side);
        Assert.Equal(0.565, voice.TargetY, precision: 3);

        var left = placements.Where(p => p.Side == RemoteBuddy.App.Views.Controls.RemoteMappingSide.Left).ToArray();
        var right = placements.Where(p => p.Side == RemoteBuddy.App.Views.Controls.RemoteMappingSide.Right).ToArray();
        Assert.Equal(
            [RemoteButton.Up, RemoteButton.Left, RemoteButton.Ok, RemoteButton.Back, RemoteButton.Mute, RemoteButton.YouTube, RemoteButton.Power],
            left.Select(p => p.Button).ToArray());
        Assert.Equal(
            [RemoteButton.Right, RemoteButton.Down, RemoteButton.Home, RemoteButton.VolumeUp, RemoteButton.VolumeDown, RemoteButton.Netflix, RemoteButton.Custom],
            right.Select(p => p.Button).ToArray());

        double[] leftYs = left.Select(p => p.TargetY).Append(voice.TargetY).Order().ToArray();
        Assert.True(leftYs[0] * canvasHeight >= 34);
        Assert.True(leftYs[^1] * canvasHeight <= canvasHeight - 34);
        for (int i = 1; i < leftYs.Length; i++)
        {
            Assert.True((leftYs[i] - leftYs[i - 1]) * canvasHeight > 72);
        }

        double[] rightYs = right.Select(p => p.TargetY).Order().ToArray();
        Assert.True(rightYs[0] * canvasHeight >= 34);
        Assert.True(rightYs[^1] * canvasHeight <= canvasHeight - 34);
        for (int i = 1; i < rightYs.Length; i++)
        {
            Assert.True((rightYs[i] - rightYs[i - 1]) * canvasHeight > 72);
        }
    }

    [Fact]
    public void ApplyHardwareModelRefinement_UpgradesGoogleG9N9NToGY3LE_AndMigratesInputToCustom()
    {
        var device = new RemoteDevice
        {
            Id = "gy3le",
            Name = "Google TV Remote",
            ModelType = RemoteModelType.GoogleG9N9N,
            Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
        };
        device.Mappings.Single(m => m.Button == RemoteButton.Input)
            .SetConfiguredAction(ButtonTrigger.SingleClick, new ConfiguredButtonAction { Action = ButtonAction.OpenCommonPhrases });

        var info = new RemoteDeviceInformation(0x112233445566, PnpId: (0x18D1, 0x9451));
        Assert.True(device.ApplyHardwareModelRefinement(info));
        Assert.Equal(RemoteModelType.GoogleGY3LE, device.ModelType);
        Assert.DoesNotContain(device.Mappings, m => m.Button == RemoteButton.Input);
        var custom = Assert.Single(device.Mappings, m => m.Button == RemoteButton.Custom);
        Assert.Equal(ButtonAction.OpenCommonPhrases, custom.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
    }

    [Fact]
    public void ApplyHardwareModelRefinement_MigratesAppOverridesAcrossTriggersAndDirections()
    {
        var g9ToGy3le = new RemoteDevice
        {
            Id = "test",
            Name = "Google TV Remote",
            ModelType = RemoteModelType.GoogleG9N9N,
            Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
        };
        var inputOverride = new ButtonMapping { Button = RemoteButton.Input };
        inputOverride.SetConfiguredAction(ButtonTrigger.SingleClick, new ConfiguredButtonAction { Action = ButtonAction.OpenCommonPhrases });
        inputOverride.SetConfiguredAction(ButtonTrigger.DoubleClick, new ConfiguredButtonAction { Action = ButtonAction.Copy });
        inputOverride.SetConfiguredAction(ButtonTrigger.LongPress, new ConfiguredButtonAction { Action = ButtonAction.Paste });
        g9ToGy3le.ApplicationButtonProfiles.Add(new ApplicationButtonProfile { ExecutablePath = "example.exe", Overrides = [inputOverride] });

        // Profile with explicit Custom override keeps it untouched.
        var explicitCustom = new ButtonMapping { Button = RemoteButton.Custom };
        explicitCustom.SetConfiguredAction(ButtonTrigger.SingleClick, new ConfiguredButtonAction { Action = ButtonAction.NextTrack });
        var secondInput = new ButtonMapping { Button = RemoteButton.Input };
        secondInput.SetConfiguredAction(ButtonTrigger.SingleClick, new ConfiguredButtonAction { Action = ButtonAction.OpenCommonPhrases });
        g9ToGy3le.ApplicationButtonProfiles.Add(new ApplicationButtonProfile { ExecutablePath = "keep.exe", Overrides = [secondInput, explicitCustom] });

        // Sparse profile without Input override must stay empty.
        g9ToGy3le.ApplicationButtonProfiles.Add(new ApplicationButtonProfile { ExecutablePath = "empty.exe", Overrides = [] });

        Assert.True(g9ToGy3le.ApplyHardwareModelRefinement(new RemoteDeviceInformation(0x112233445566, PnpId: (0x18D1, 0x9451))));
        Assert.Equal(RemoteModelType.GoogleGY3LE, g9ToGy3le.ModelType);

        var resolved = g9ToGy3le.ResolveButtonMapping(RemoteButton.Custom, "example.exe", out bool viaApp);
        Assert.True(viaApp);
        Assert.Equal(ButtonAction.OpenCommonPhrases, resolved!.GetEffectiveAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.Copy, resolved.GetEffectiveAction(ButtonTrigger.DoubleClick).Action);
        Assert.Equal(ButtonAction.Paste, resolved.GetEffectiveAction(ButtonTrigger.LongPress).Action);

        var kept = g9ToGy3le.ResolveButtonMapping(RemoteButton.Custom, "keep.exe", out bool viaKeep);
        Assert.True(viaKeep);
        Assert.Equal(ButtonAction.NextTrack, kept!.GetEffectiveAction(ButtonTrigger.SingleClick).Action);

        Assert.Empty(g9ToGy3le.ApplicationButtonProfiles.Single(p => p.ExecutablePath == "empty.exe").Overrides);

        // Reverse refinement GY3LE -> G9N9N migrates Custom back to Input.
        Assert.True(g9ToGy3le.ApplyModelTypeChange(RemoteModelType.GoogleG9N9N));
        var backToInput = g9ToGy3le.ResolveButtonMapping(RemoteButton.Input, "example.exe", out bool viaBack);
        Assert.True(viaBack);
        Assert.Equal(ButtonAction.OpenCommonPhrases, backToInput!.GetEffectiveAction(ButtonTrigger.SingleClick).Action);

        // GY3LE -> ZTKAIR57 migrates Custom to Input.
        var gy3leToZtka = new RemoteDevice
        {
            Id = "ztka",
            Name = "Google TV Remote",
            ModelType = RemoteModelType.GoogleGY3LE,
            Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleGY3LE)
        };
        var ztkaOverride = new ButtonMapping { Button = RemoteButton.Custom };
        ztkaOverride.SetConfiguredAction(ButtonTrigger.SingleClick, new ConfiguredButtonAction { Action = ButtonAction.OpenCommonPhrases });
        gy3leToZtka.ApplicationButtonProfiles.Add(new ApplicationButtonProfile { ExecutablePath = "app.exe", Overrides = [ztkaOverride] });
        Assert.True(gy3leToZtka.ApplyHardwareModelRefinement(new RemoteDeviceInformation(0x112233445577, ModelNumber: "ZTKA-IR57", PnpId: (0x18D1, 0x9451))));
        var ztkaResolved = gy3leToZtka.ResolveButtonMapping(RemoteButton.Input, "app.exe", out bool viaZtka);
        Assert.True(viaZtka);
        Assert.Equal(ButtonAction.OpenCommonPhrases, ztkaResolved!.GetEffectiveAction(ButtonTrigger.SingleClick).Action);
    }

    [Fact]
    public void ConfigService_UpsertModelChange_MigratesAppOverridesAndPersistsReload()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-w07-config-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var existing = new RemoteDevice
            {
                Id = "112233445566",
                BluetoothAddress = 0x112233445566,
                Name = "Google TV Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };
            var inputOverride = new ButtonMapping { Button = RemoteButton.Input };
            inputOverride.SetConfiguredAction(ButtonTrigger.SingleClick, new ConfiguredButtonAction { Action = ButtonAction.OpenCommonPhrases });
            existing.ApplicationButtonProfiles.Add(new ApplicationButtonProfile { ExecutablePath = "example.exe", Overrides = [inputOverride] });
            config.Current.Devices.Add(existing);
            Assert.True(config.Save());

            var updated = new RemoteDevice
            {
                Id = existing.Id,
                BluetoothAddress = existing.BluetoothAddress,
                Name = existing.Name,
                ModelType = RemoteModelType.GoogleGY3LE
            };
            Assert.True(config.TrySaveOnboarding(null, updated, completed: null, out _));

            var reloaded = new ConfigService(path).Current.Devices.Single();
            Assert.Equal(RemoteModelType.GoogleGY3LE, reloaded.ModelType);
            var resolved = reloaded.ResolveButtonMapping(RemoteButton.Custom, "example.exe", out bool viaApp);
            Assert.True(viaApp);
            Assert.Equal(ButtonAction.OpenCommonPhrases, resolved!.GetEffectiveAction(ButtonTrigger.SingleClick).Action);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void CustomShortcut_PersistsDisplaysPlainSummaryAndClearsWhenActionChanges()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-usbip-mapping-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9",
                Name = "G9N9N",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;

            var vm = new MappingViewModel(config, openWizard: null, isAdministrator: () => false);

            vm.BeginEdit(RemoteButton.YouTube, ButtonTrigger.SingleClick);
            vm.ApplyCustomShortcut("Ctrl+Alt+O", ButtonAction.CustomShortcut);

            Assert.Equal("Ctrl+Alt+O", vm.GetActionSummary(RemoteButton.YouTube, ButtonTrigger.SingleClick));

            var reloaded = new ConfigService(path).Current.Devices.Single().Mappings
                .Single(m => m.Button == RemoteButton.YouTube).GetConfiguredAction(ButtonTrigger.SingleClick);
            Assert.Equal(ButtonAction.CustomShortcut, reloaded.Action);
            Assert.Equal("Ctrl+Alt+O", reloaded.Shortcut);
            Assert.Equal(ShortcutDeliveryMode.Standard, reloaded.DeliveryMode);

            vm.SelectAction(ButtonAction.CycleVoiceInputMode);
            Assert.Null(vm.GetConfiguredAction(RemoteButton.YouTube, ButtonTrigger.SingleClick).Shortcut);
            Assert.Equal(ShortcutDeliveryMode.Standard,
                vm.GetConfiguredAction(RemoteButton.YouTube, ButtonTrigger.SingleClick).DeliveryMode);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void RemoteMappingCanvasControl_SetsDistinctButtonCardAutomationNames()
    {
        Exception? threadEx = null;
        string configPath = Path.Combine(Path.GetTempPath(), $"rb-canvas-a11y-{Guid.NewGuid():N}.json");
        var thread = new Thread(() =>
        {
            try
            {
                var config = new ConfigService(configPath);
                config.Update(c => c.Devices.Add(new RemoteDevice
                {
                    Id = "g9n9n-a11y",
                    Name = "Chromecast Remote",
                    ModelType = RemoteModelType.GoogleG9N9N
                }));
                var vm = new MappingViewModel(config);

                var canvas = new RemoteMappingCanvasControl { DataContext = vm };
                var rootCanvas = LogicalTreeHelper.FindLogicalNode(canvas, "RootCanvas") as Canvas;
                Assert.NotNull(rootCanvas);

                var cardNames = rootCanvas!.Children.OfType<Border>()
                    .Select(AutomationProperties.GetName)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .ToList();

                string voiceName = AppLocalization.Get("Onboarding_Key_Voice");
                Assert.Single(cardNames, name => name == voiceName);

                var placements = RemoteCatalog.Get(RemoteModelType.GoogleG9N9N).MappingCanvas.ButtonPlacements;
                foreach (var placement in placements)
                {
                    Assert.Contains(MappingItemViewModel.GetButtonDisplayName(placement.Button), cardNames);
                }

                canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent, canvas));
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (File.Exists(configPath)) File.Delete(configPath);
        if (File.Exists(configPath + ".bak")) File.Delete(configPath + ".bak");

        if (threadEx != null) throw threadEx;
    }

    [Fact]
    public void RemoteMappingCanvasControl_DeferBuildUntilLoaded_SkipsPrematureBuildAndDeduplicatesIdenticalLayout()
    {
        Exception? threadEx = null;
        string configPath = Path.Combine(Path.GetTempPath(), $"rb-canvas-defer-{Guid.NewGuid():N}.json");
        var thread = new Thread(() =>
        {
            try
            {
                var config = new ConfigService(configPath);
                config.Update(c => c.Devices.Add(new RemoteDevice
                {
                    Id = "g9n9n-defer",
                    Name = "Chromecast Remote",
                    ModelType = RemoteModelType.GoogleG9N9N
                }));
                var vm = new MappingViewModel(config);

                var canvas = new RemoteMappingCanvasControl
                {
                    DeferBuildUntilLoaded = true,
                    DataContext = vm,
                    Width = 780
                };
                Assert.Equal(0, canvas.RebuildCountForTest);

                canvas.Measure(new Size(780, 500));
                canvas.Arrange(new Rect(0, 0, 780, 500));
                canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent, canvas));
                Assert.Equal(1, canvas.RebuildCountForTest);

                // Raising Loaded again with identical render state must be a no-op.
                canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent, canvas));
                Assert.Equal(1, canvas.RebuildCountForTest);

                canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent, canvas));
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (File.Exists(configPath)) File.Delete(configPath);
        if (File.Exists(configPath + ".bak")) File.Delete(configPath + ".bak");

        if (threadEx != null) throw threadEx;
    }

    [Fact]
    public void RemoteMappingCanvasControl_CoalescesBurstUpdatesFromBeginEditAndCloseEditor()
    {
        Exception? threadEx = null;
        string configPath = Path.Combine(Path.GetTempPath(), $"rb-canvas-coalesce-{Guid.NewGuid():N}.json");
        var thread = new Thread(() =>
        {
            Window? window = null;
            try
            {
                var config = new ConfigService(configPath);
                config.Update(c => c.Devices.Add(new RemoteDevice
                {
                    Id = "g9n9n-coalesce",
                    Name = "Chromecast Remote",
                    ModelType = RemoteModelType.GoogleG9N9N
                }));
                var vm = new MappingViewModel(config);

                var canvas = new RemoteMappingCanvasControl
                {
                    DeferBuildUntilLoaded = true,
                    DataContext = vm
                };
                window = new Window
                {
                    Content = canvas,
                    Width = 820,
                    Height = 620,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    WindowStyle = WindowStyle.None,
                    AllowsTransparency = true,
                    Opacity = 0,
                    Left = -10000,
                    Top = -10000
                };
                window.Show();
                PumpDispatcherRender();

                Assert.True(canvas.IsLoaded);
                int afterLoad = canvas.RebuildCountForTest;
                Assert.True(afterLoad >= 1);

                vm.BeginEdit(RemoteButton.Ok, ButtonTrigger.DoubleClick);
                PumpDispatcherRender();
                Assert.Equal(afterLoad + 1, canvas.RebuildCountForTest);

                vm.CloseEditor();
                PumpDispatcherRender();
                Assert.Equal(afterLoad + 2, canvas.RebuildCountForTest);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                window?.Close();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (File.Exists(configPath)) File.Delete(configPath);
        if (File.Exists(configPath + ".bak")) File.Delete(configPath + ".bak");

        if (threadEx != null) throw threadEx;

        static void PumpDispatcherRender()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(
                DispatcherPriority.ContextIdle,
                new DispatcherOperationCallback(_ =>
                {
                    frame.Continue = false;
                    return null;
                }),
                null);
            Dispatcher.PushFrame(frame);
        }
    }

    [Fact]
    public void CustomApplicationArguments_CollapsedByDefault_PersistsForDesktop_AndHidesForPackagedApp()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-custom-app-args-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9",
                Name = "G9N9N",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;

            var vm = new MappingViewModel(config);
            vm.BeginEdit(RemoteButton.YouTube, ButtonTrigger.SingleClick);
            vm.SelectCategory(ButtonActionCategory.Applications);
            vm.SelectAction(ButtonAction.OpenCustomApplication);

            // Desktop custom app: can edit arguments, collapsed by default
            vm.AddCustomApplication(@"C:\Windows\System32\msdt.exe");
            Assert.True(vm.CanEditCustomApplicationArguments);
            Assert.False(vm.IsCustomApplicationArgumentsExpanded);
            Assert.False(vm.HasCustomApplicationArgumentsInput);

            // Typing arguments persists trimmed value to config
            vm.CustomApplicationArgumentsInput = "  /id AudioPlaybackDiagnostic  ";
            vm.ApplyForm();
            Assert.True(vm.HasCustomApplicationArgumentsInput);
            var reloaded = new ConfigService(path).Current.Devices.Single().Mappings
                .Single(m => m.Button == RemoteButton.YouTube).GetConfiguredAction(ButtonTrigger.SingleClick);
            Assert.Equal("/id AudioPlaybackDiagnostic", reloaded.Arguments);

            // A non-repeatable single click must not replace the existing long press.
            vm.BeginEdit(RemoteButton.YouTube, ButtonTrigger.LongPress);
            vm.SelectAction(ButtonAction.Copy);
            Assert.False(vm.CanUseRepeat);
            vm.SelectHoldRepeatCommand.Execute(null);
            Assert.Equal(ButtonAction.Copy, vm.EditingConfiguredAction.Action);

            // Reopening SingleClick auto-expands arguments section when non-empty
            vm.BeginEdit(RemoteButton.YouTube, ButtonTrigger.SingleClick);
            Assert.True(vm.IsCustomApplicationArgumentsExpanded);
            Assert.Equal("/id AudioPlaybackDiagnostic", vm.CustomApplicationArgumentsInput);

            // Clear button resets arguments
            vm.ClearCustomApplicationArgumentsCommand.Execute(null);
            vm.ApplyForm();
            Assert.Equal(string.Empty, vm.CustomApplicationArgumentsInput);
            Assert.False(vm.HasCustomApplicationArgumentsInput);
            Assert.Null(vm.GetConfiguredAction(RemoteButton.YouTube, ButtonTrigger.SingleClick).Arguments);

            // Re-set arguments, re-selecting the same desktop app preserves them
            vm.CustomApplicationArgumentsInput = "/id AudioPlaybackDiagnostic";
            string msdtProfileId = vm.SelectedCustomApplication!.Id;
            vm.SelectCustomApplication(msdtProfileId);
            Assert.Equal("/id AudioPlaybackDiagnostic", vm.CustomApplicationArgumentsInput);

            // Switching to another desktop app clears stale arguments and collapses the section
            vm.AddCustomApplication(@"C:\Windows\System32\notepad.exe");
            Assert.True(vm.CanEditCustomApplicationArguments);
            Assert.False(vm.IsCustomApplicationArgumentsExpanded);
            Assert.Equal(string.Empty, vm.CustomApplicationArgumentsInput);
            Assert.Null(vm.GetConfiguredAction(RemoteButton.YouTube, ButtonTrigger.SingleClick).Arguments);

            // Re-set arguments, then switch to a packaged UWP/MSIX app: hides editor and clears arguments
            vm.CustomApplicationArgumentsInput = "/A";
            vm.AddCustomApplication(
                @"C:\Program Files\WindowsApps\Vendor.Editor_1.0.0.0_x64__abcd123456789\Editor.exe",
                applicationUserModelId: "Vendor.Editor_abcd123456789!Editor",
                catalogName: "Packaged Editor");
            Assert.False(vm.CanEditCustomApplicationArguments);
            Assert.False(vm.IsCustomApplicationArgumentsExpanded);
            Assert.Equal(string.Empty, vm.CustomApplicationArgumentsInput);
            Assert.Null(vm.GetConfiguredAction(RemoteButton.YouTube, ButtonTrigger.SingleClick).Arguments);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void DeleteCustomApplication_CountsAndClearsReferencesAcrossDevicesTriggersAndAppOverrides()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-delete-custom-app-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var targetProfile = new CustomApplicationProfile
            {
                Id = "target-app",
                DisplayName = "TargetApp",
                ExecutablePath = @"C:\Tools\TargetApp.exe"
            };
            var keepProfile = new CustomApplicationProfile
            {
                Id = "keep-app",
                DisplayName = "KeepApp",
                ExecutablePath = @"C:\Tools\KeepApp.exe"
            };
            config.Current.CustomApplications.AddRange([targetProfile, keepProfile]);

            var selectedDev = new RemoteDevice
            {
                Id = "dev-selected",
                Name = "G9N9N",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };
            selectedDev.Mappings.Single(m => m.Button == RemoteButton.YouTube)
                .SetConfiguredAction(ButtonTrigger.SingleClick, new ConfiguredButtonAction
                {
                    Action = ButtonAction.OpenCustomApplication,
                    ApplicationProfileId = targetProfile.Id,
                    Arguments = "--flag"
                });
            selectedDev.Mappings.Single(m => m.Button == RemoteButton.Netflix)
                .SetConfiguredAction(ButtonTrigger.DoubleClick, new ConfiguredButtonAction
                {
                    Action = ButtonAction.OpenCustomApplication,
                    ApplicationProfileId = targetProfile.Id
                });
            selectedDev.Mappings.Single(m => m.Button == RemoteButton.Input)
                .SetConfiguredAction(ButtonTrigger.LongPress, new ConfiguredButtonAction
                {
                    Action = ButtonAction.OpenCustomApplication,
                    ApplicationProfileId = targetProfile.Id
                });
            // Make global Home SingleClick an unset OpenCustomApplication so clearing the per-app override prunes it as redundant
            selectedDev.Mappings.Single(m => m.Button == RemoteButton.Home)
                .SetConfiguredAction(ButtonTrigger.SingleClick, new ConfiguredButtonAction
                {
                    Action = ButtonAction.OpenCustomApplication
                });
            selectedDev.Mappings.Single(m => m.Button == RemoteButton.Home)
                .SetConfiguredAction(ButtonTrigger.DoubleClick, new ConfiguredButtonAction
                {
                    Action = ButtonAction.OpenCustomApplication,
                    ApplicationProfileId = keepProfile.Id
                });
            // Non-custom action carrying a stale ApplicationProfileId should not be counted, but its stale ID must be cleared
            selectedDev.Mappings.Single(m => m.Button == RemoteButton.Mute)
                .SetConfiguredAction(ButtonTrigger.SingleClick, new ConfiguredButtonAction
                {
                    Action = ButtonAction.PlayPause,
                    ApplicationProfileId = targetProfile.Id
                });
            selectedDev.ApplicationButtonProfiles.Add(new ApplicationButtonProfile
            {
                ExecutablePath = @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                Overrides =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Home,
                        SingleClick = new ConfiguredButtonAction
                        {
                            Action = ButtonAction.OpenCustomApplication,
                            ApplicationProfileId = targetProfile.Id,
                            Arguments = "--incognito"
                        }
                    }
                ]
            });

            var otherDev = new RemoteDevice
            {
                Id = "dev-other",
                Name = "Xiaomi",
                ModelType = RemoteModelType.XiaomiRC003,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.XiaomiRC003)
            };
            otherDev.Mappings.Single(m => m.Button == RemoteButton.Power)
                .SetConfiguredAction(ButtonTrigger.SingleClick, new ConfiguredButtonAction
                {
                    Action = ButtonAction.OpenCustomApplication,
                    ApplicationProfileId = targetProfile.Id,
                    Arguments = "/x"
                });
            otherDev.Mappings.Single(m => m.Button == RemoteButton.Back)
                .SetConfiguredAction(ButtonTrigger.LongPress, new ConfiguredButtonAction
                {
                    Action = ButtonAction.OpenCustomApplication,
                    ApplicationProfileId = targetProfile.Id
                });
            otherDev.ApplicationButtonProfiles.Add(new ApplicationButtonProfile
            {
                ExecutablePath = @"C:\Users\User\AppData\Local\Programs\Microsoft VS Code\Code.exe",
                Overrides =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.LiveTv,
                        SingleClick = new ConfiguredButtonAction
                        {
                            Action = ButtonAction.OpenCustomApplication,
                            ApplicationProfileId = targetProfile.Id,
                            Arguments = "--reuse-window"
                        }
                    }
                ]
            });

            config.Current.Devices.AddRange([selectedDev, otherDev]);
            config.Current.SelectedDeviceId = selectedDev.Id;
            config.Save();

            var vm = new MappingViewModel(config);
            Assert.Equal(7, vm.GetCustomApplicationReferenceCount(targetProfile.Id));
            Assert.Equal(1, vm.GetCustomApplicationReferenceCount(keepProfile.Id));

            vm.BeginEdit(RemoteButton.YouTube, ButtonTrigger.SingleClick);
            Assert.Equal("--flag", vm.CustomApplicationArgumentsInput);

            vm.DeleteCustomApplication(targetProfile.Id);

            Assert.Equal(0, vm.GetCustomApplicationReferenceCount(targetProfile.Id));
            Assert.Single(config.Current.CustomApplications, p => p.Id == keepProfile.Id);
            Assert.Null(vm.SelectedCustomApplication);
            Assert.Equal(string.Empty, vm.CustomApplicationArgumentsInput);
            Assert.True(vm.ShowCustomApplicationEditor);

            var youtubeSingle = vm.GetConfiguredAction(RemoteButton.YouTube, ButtonTrigger.SingleClick);
            Assert.Equal(ButtonAction.OpenCustomApplication, youtubeSingle.Action);
            Assert.Null(youtubeSingle.ApplicationProfileId);
            Assert.Null(youtubeSingle.Arguments);

            var netflixDouble = vm.GetConfiguredAction(RemoteButton.Netflix, ButtonTrigger.DoubleClick);
            Assert.Equal(ButtonAction.OpenCustomApplication, netflixDouble.Action);
            Assert.Null(netflixDouble.ApplicationProfileId);

            var inputLong = vm.GetConfiguredAction(RemoteButton.Input, ButtonTrigger.LongPress);
            Assert.Equal(ButtonAction.OpenCustomApplication, inputLong.Action);
            Assert.Null(inputLong.ApplicationProfileId);

            Assert.Equal(AppLocalization.Get("Action_CustomApp_Unset"), vm.GetActionSummary(RemoteButton.Netflix, ButtonTrigger.DoubleClick));

            // Stale ID on PlayPause was cleared without altering the action
            var muteAction = vm.GetConfiguredAction(RemoteButton.Mute, ButtonTrigger.SingleClick);
            Assert.Equal(ButtonAction.PlayPause, muteAction.Action);
            Assert.Null(muteAction.ApplicationProfileId);

            // Unrelated custom app reference stays intact
            var keepAction = vm.GetConfiguredAction(RemoteButton.Home, ButtonTrigger.DoubleClick);
            Assert.Equal(ButtonAction.OpenCustomApplication, keepAction.Action);
            Assert.Equal(keepProfile.Id, keepAction.ApplicationProfileId);

            // Verify disk persistence across both devices and their per-app overrides
            var reloaded = new ConfigService(path).Current;
            Assert.Single(reloaded.CustomApplications, p => p.Id == keepProfile.Id);

            var reloadedSelected = reloaded.Devices.Single(d => d.Id == selectedDev.Id);
            var reloadedYoutube = reloadedSelected.Mappings.Single(m => m.Button == RemoteButton.YouTube).GetConfiguredAction(ButtonTrigger.SingleClick);
            Assert.Equal(ButtonAction.OpenCustomApplication, reloadedYoutube.Action);
            Assert.Null(reloadedYoutube.ApplicationProfileId);
            Assert.Null(reloadedYoutube.Arguments);
            // Redundant per-app override was pruned because global Home SingleClick is also unset OpenCustomApplication
            Assert.Empty(reloadedSelected.ApplicationButtonProfiles.Single(p => p.ExecutablePath.EndsWith("chrome.exe", StringComparison.OrdinalIgnoreCase)).Overrides);

            var reloadedOther = reloaded.Devices.Single(d => d.Id == otherDev.Id);
            var otherPower = reloadedOther.Mappings.Single(m => m.Button == RemoteButton.Power).GetConfiguredAction(ButtonTrigger.SingleClick);
            Assert.Equal(ButtonAction.OpenCustomApplication, otherPower.Action);
            Assert.Null(otherPower.ApplicationProfileId);
            Assert.Null(otherPower.Arguments);
            var otherBackLong = reloadedOther.Mappings.Single(m => m.Button == RemoteButton.Back).GetConfiguredAction(ButtonTrigger.LongPress);
            Assert.Equal(ButtonAction.OpenCustomApplication, otherBackLong.Action);
            Assert.Null(otherBackLong.ApplicationProfileId);
            // Non-selected device's per-app override had its target app and arguments cleared
            var code = Assert.Single(reloadedOther.ApplicationButtonProfiles,
                profile => profile.ExecutablePath.EndsWith("Code.exe", StringComparison.OrdinalIgnoreCase));
            var otherOverride = Assert.Single(code.Overrides);
            Assert.Equal(RemoteButton.LiveTv, otherOverride.Button);
            Assert.Equal(ButtonAction.OpenCustomApplication, otherOverride.SingleClick!.Action);
            Assert.Null(otherOverride.SingleClick.ApplicationProfileId);
            Assert.Null(otherOverride.SingleClick.Arguments);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void CustomApplicationItemViewModel_ReflectsInstalledStateAndNotInstalledSuffix()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-custom-app-installed-{Guid.NewGuid():N}.json");
        string existingExe = Path.Combine(Path.GetTempPath(), $"rb-existing-app-{Guid.NewGuid():N}.exe");
        try
        {
            File.WriteAllText(existingExe, string.Empty);
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9",
                Name = "G9N9N",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;
            config.Current.CustomApplications.AddRange(
            [
                new CustomApplicationProfile { Id = "existing", DisplayName = "ExistingApp", ExecutablePath = existingExe },
                new CustomApplicationProfile { Id = "missing", DisplayName = "MissingApp", ExecutablePath = @"C:\NonExistent\MissingApp.exe" },
                new CustomApplicationProfile
                {
                    Id = "packaged-valid",
                    DisplayName = "PackagedValid",
                    ExecutablePath = @"C:\Program Files\WindowsApps\Vendor.App_1.0.0.0_x64__abcd123456789\App.exe",
                    ApplicationUserModelId = "Vendor.App_abcd123456789!App"
                },
                new CustomApplicationProfile
                {
                    Id = "packaged-invalid",
                    DisplayName = "PackagedInvalid",
                    ExecutablePath = @"C:\Program Files\WindowsApps\Bad\App.exe",
                    ApplicationUserModelId = "invalid aumid"
                }
            ]);

            var vm = new MappingViewModel(config);
            vm.BeginEdit(RemoteButton.YouTube, ButtonTrigger.SingleClick);
            vm.SelectCategory(ButtonActionCategory.Applications);
            vm.SelectAction(ButtonAction.OpenCustomApplication);

            var existingItem = vm.CustomApplications.Single(a => a.Id == "existing");
            Assert.True(existingItem.IsInstalled);
            Assert.Equal("ExistingApp", existingItem.Label);

            var missingItem = vm.CustomApplications.Single(a => a.Id == "missing");
            Assert.False(missingItem.IsInstalled);
            Assert.Equal("MissingApp" + AppLocalization.Get("Mapping_NotInstalledSuffix"), missingItem.Label);

            var packagedValidItem = vm.CustomApplications.Single(a => a.Id == "packaged-valid");
            Assert.True(packagedValidItem.IsInstalled);
            Assert.Equal("PackagedValid", packagedValidItem.Label);

            var packagedInvalidItem = vm.CustomApplications.Single(a => a.Id == "packaged-invalid");
            Assert.False(packagedInvalidItem.IsInstalled);
            Assert.Equal("PackagedInvalid" + AppLocalization.Get("Mapping_NotInstalledSuffix"), packagedInvalidItem.Label);

            // Test resolver override toggles both true and false branches
            vm.SetCustomApplicationInstalledResolverForTest(p => p.Id == "missing");
            Assert.False(vm.CustomApplications.Single(a => a.Id == "existing").IsInstalled);
            Assert.True(vm.CustomApplications.Single(a => a.Id == "missing").IsInstalled);
        }
        finally
        {
            if (File.Exists(existingExe)) File.Delete(existingExe);
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void DeleteCustomApplicationConfirmationStrings_FormatSingleAndMultipleInBothLanguages()
    {
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
            string zhSingle = AppLocalization.Format("Mapping_DeleteCustomAppConfirmMsgSingle", "MyApp");
            string zhMultiple = AppLocalization.Format("Mapping_DeleteCustomAppConfirmMsgMultiple", "MyApp", 3);
            Assert.Contains("MyApp", zhSingle);
            Assert.Contains("1", zhSingle);
            Assert.Contains("MyApp", zhMultiple);
            Assert.Contains("3", zhMultiple);

            AppLocalization.SetLanguage(AppLocalization.EnglishCode);
            string enSingle = AppLocalization.Format("Mapping_DeleteCustomAppConfirmMsgSingle", "MyApp");
            string enMultiple = AppLocalization.Format("Mapping_DeleteCustomAppConfirmMsgMultiple", "MyApp", 3);
            Assert.Contains("MyApp", enSingle);
            Assert.Contains("1 button mapping", enSingle);
            Assert.Contains("MyApp", enMultiple);
            Assert.Contains("3 button mappings", enMultiple);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public void DirectPassthrough_LocksSecondaryTriggersWhilePreservingSavedActionsAcrossGlobalAndAppScopes()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-passthrough-lock-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9",
                Name = "G9N9N",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;

            var vm = new MappingViewModel(config);

            void VerifyLockAndRestore(RemoteButton button)
            {
                vm.BeginEdit(button, ButtonTrigger.SingleClick);
                vm.SelectAction(ButtonAction.ArrowUp);
                vm.SwitchEditingTrigger(ButtonTrigger.DoubleClick);
                Assert.Equal(ButtonTrigger.DoubleClick, vm.EditingTrigger);
                vm.SelectAction(ButtonAction.Copy);
                vm.SwitchEditingTrigger(ButtonTrigger.LongPress);
                Assert.Equal(ButtonTrigger.LongPress, vm.EditingTrigger);
                vm.SelectAction(ButtonAction.PlayPause);

                // Switch SingleClick to DirectPassthrough -> DoubleClick & LongPress are locked.
                vm.SwitchEditingTrigger(ButtonTrigger.SingleClick);
                vm.SelectAction(ButtonAction.DirectPassthrough);
                Assert.False(vm.CanEditGesture(button, ButtonTrigger.DoubleClick));
                Assert.False(vm.CanEditGesture(button, ButtonTrigger.LongPress));
                Assert.False(vm.CanSelectDoubleClick);
                Assert.False(vm.CanSelectLongPress);
                Assert.Equal("—", vm.GetActionSummary(button, ButtonTrigger.DoubleClick));
                Assert.Equal("—", vm.GetActionSummary(button, ButtonTrigger.LongPress));

                // Attempting to edit or switch to DoubleClick/LongPress stays on SingleClick.
                vm.SwitchEditingTrigger(ButtonTrigger.DoubleClick);
                Assert.Equal(ButtonTrigger.SingleClick, vm.EditingTrigger);
                vm.SwitchEditingTrigger(ButtonTrigger.LongPress);
                Assert.Equal(ButtonTrigger.SingleClick, vm.EditingTrigger);
                vm.BeginEdit(button, ButtonTrigger.DoubleClick);
                Assert.Equal(ButtonTrigger.SingleClick, vm.EditingTrigger);
                vm.BeginEdit(button, ButtonTrigger.LongPress);
                Assert.Equal(ButtonTrigger.SingleClick, vm.EditingTrigger);

                // Switching SingleClick back to a mapped action unlocks and preserves saved DoubleClick/LongPress.
                vm.SelectAction(ButtonAction.ArrowUp);
                Assert.True(vm.CanEditGesture(button, ButtonTrigger.DoubleClick));
                Assert.True(vm.CanEditGesture(button, ButtonTrigger.LongPress));
                Assert.True(vm.CanSelectDoubleClick);
                Assert.True(vm.CanSelectLongPress);
                Assert.Equal(ButtonAction.Copy, vm.GetConfiguredAction(button, ButtonTrigger.DoubleClick).Action);
                Assert.Equal(ButtonAction.PlayPause, vm.GetConfiguredAction(button, ButtonTrigger.LongPress).Action);
            }

            // 1. Global scope
            VerifyLockAndRestore(RemoteButton.Up);

            // 2. Per-application scope
            vm.AddApplicationMapping(@"C:\Apps\demo.exe");
            VerifyLockAndRestore(RemoteButton.Down);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }


    [Fact]
    public void ClearEditingAction_AvailableForAnyNonDisabledTrigger()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-clear-label-{Guid.NewGuid():N}.json");
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9",
                Name = "G9N9N",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;

            var vm = new MappingViewModel(config);
            foreach (string lang in new[] { AppLocalization.ChineseCode, AppLocalization.EnglishCode })
            {
                AppLocalization.SetLanguage(lang);
                vm.RefreshLocalization();

                // SingleClick defaults to ArrowUp -> visible and clearable
                vm.BeginEdit(RemoteButton.Up, ButtonTrigger.SingleClick);
                Assert.True(vm.ShowClearEditingAction);
                Assert.True(vm.CanClearEditingAction);
                Assert.Equal(AppLocalization.Get("Mapping_ClearAction"), vm.ClearEditingActionLabel);
                Assert.Equal(AppLocalization.Get("Mapping_ClearActionTip"), vm.ClearEditingActionToolTip);

                // DoubleClick defaults to Disabled -> still visible as checked state, clearable once assigned
                vm.SwitchEditingTrigger(ButtonTrigger.DoubleClick);
                Assert.True(vm.ShowClearEditingAction);
                Assert.False(vm.CanClearEditingAction);
                vm.SelectAction(ButtonAction.Copy);
                Assert.True(vm.ShowClearEditingAction);
                Assert.True(vm.CanClearEditingAction);
                vm.ClearEditingAction();
                Assert.Equal(ButtonAction.Disabled, vm.GetConfiguredAction(RemoteButton.Up, ButtonTrigger.DoubleClick).Action);
                Assert.True(vm.ShowClearEditingAction);
                Assert.False(vm.CanClearEditingAction);

                // LongPress defaults to RepeatSingleClick -> visible and clearable
                vm.SwitchEditingTrigger(ButtonTrigger.LongPress);
                Assert.True(vm.ShowClearEditingAction);
                Assert.True(vm.CanClearEditingAction);
                Assert.Equal(AppLocalization.Get("Mapping_ClearAction"), vm.ClearEditingActionLabel);
                Assert.Equal(AppLocalization.Get("Mapping_ClearActionTip"), vm.ClearEditingActionToolTip);

                // DirectPassthrough locks DoubleClick/LongPress -> hidden there
                vm.SwitchEditingTrigger(ButtonTrigger.SingleClick);
                vm.SelectCategory(ButtonActionCategory.DirectPassthrough);
                vm.SelectAction(ButtonAction.DirectPassthrough);
                Assert.True(vm.ShowClearEditingAction);
                vm.BeginEdit(RemoteButton.Up, ButtonTrigger.DoubleClick);
                // BeginEdit redirects locked secondary gestures back to SingleClick.
                Assert.Equal(ButtonTrigger.SingleClick, vm.EditingTrigger);
                vm.EditingTrigger = ButtonTrigger.DoubleClick;
                Assert.True(vm.IsDirectPassthroughLockActive);
                Assert.False(vm.ShowClearEditingAction);
                vm.EditingTrigger = ButtonTrigger.LongPress;
                Assert.True(vm.IsDirectPassthroughLockActive);
                Assert.False(vm.ShowClearEditingAction);
                vm.BeginEdit(RemoteButton.Up, ButtonTrigger.SingleClick);
                vm.RestoreDefaultAction();
            }
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void SelectedPassthroughKeyUsage_DoesNotRebuildOptionsOrLoop()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-passthrough-usage-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var device = new RemoteDevice { Id = "mi", Name = "Xiaomi", ModelType = RemoteModelType.XiaomiRC003 };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            var vm = new MappingViewModel(config);
            vm.BeginEdit(RemoteButton.Ok, ButtonTrigger.SingleClick);
            vm.SelectCategory(ButtonActionCategory.DirectPassthrough);
            Assert.False(vm.ShowDirectPassthroughKeyEditor);
            vm.SelectedPassthroughKeyUsage = 0x28;
            Assert.Equal((byte)0, vm.SelectedPassthroughKeyUsage);
            vm.SelectAction(ButtonAction.DirectPassthrough);
            Assert.True(vm.ShowDirectPassthroughKeyEditor);

            var options = vm.PassthroughKeyOptions;
            int optionNotifications = 0;
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(vm.PassthroughKeyOptions)) optionNotifications++;
            };

            vm.SelectedPassthroughKeyUsage = 0x28;
            Assert.Equal((byte)0x28, vm.SelectedPassthroughKeyUsage);
            Assert.Contains("Enter", vm.DirectPassthroughHelpText);
            Assert.Contains("0x28", vm.DirectPassthroughActiveNote);
            Assert.Equal("Enter · HID 0x28", vm.VisibleActionOptions.Single(o => o.Action == ButtonAction.DirectPassthrough).ShortcutBadge);
            Assert.Same(options, vm.PassthroughKeyOptions);
            Assert.Equal(0, optionNotifications);
            Assert.Equal((byte)0x28, new ConfigService(path).Current.Devices.Single()
                .Mappings.Single(m => m.Button == RemoteButton.Ok)
                .GetConfiguredAction(ButtonTrigger.SingleClick).PassthroughUsage);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void TextInputEdits_AreOnlySavedUponApply()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-text-coalesce-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "g9",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            });
            config.Current.SelectedDeviceId = "g9";
            config.Save();

            var vm = new MappingViewModel(config);
            vm.BeginEdit(RemoteButton.Ok, ButtonTrigger.SingleClick);
            vm.SelectAction(ButtonAction.TextSnippet);

            string beforeEdit = File.ReadAllText(path);
            bool hadBackup = File.Exists(path + ".bak");
            for (int i = 1; i <= 8; i++)
            {
                vm.SnippetInput = new string('a', i);
            }

            Assert.Equal(beforeEdit, File.ReadAllText(path));
            Assert.Equal(hadBackup, File.Exists(path + ".bak"));

            vm.ApplyForm();

            Assert.Equal(beforeEdit, File.ReadAllText(path + ".bak"));
            var persisted = new ConfigService(path).Current.Devices.Single().Mappings
                .Single(m => m.Button == RemoteButton.Ok).GetConfiguredAction(ButtonTrigger.SingleClick);
            Assert.Equal("aaaaaaaa", persisted.Text);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void RapidEditsAcrossAppMappings_PersistEveryButton()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-app-rapid-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "g9",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            });
            config.Current.SelectedDeviceId = "g9";
            config.Save();

            var vm = new MappingViewModel(config);
            vm.AddApplicationMapping(@"C:\Apps\chrome.exe");

            vm.BeginEdit(RemoteButton.Ok, ButtonTrigger.SingleClick);
            vm.SelectAction(ButtonAction.TextSnippet);
            vm.SnippetInput = "first";
            vm.ApplyForm();

            vm.BeginEdit(RemoteButton.Up, ButtonTrigger.SingleClick);
            vm.SelectAction(ButtonAction.TextSnippet);
            vm.SnippetInput = "second";
            vm.ApplyForm();

            var profile = Assert.Single(new ConfigService(path).Current.Devices.Single().ApplicationButtonProfiles,
                p => p.ExecutablePath.EndsWith("chrome.exe", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("first", Assert.Single(profile.Overrides, o => o.Button == RemoteButton.Ok)
                .GetConfiguredAction(ButtonTrigger.SingleClick).Text);
            Assert.Equal("second", Assert.Single(profile.Overrides, o => o.Button == RemoteButton.Up)
                .GetConfiguredAction(ButtonTrigger.SingleClick).Text);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void CustomShortcutSequence_EditingDelayValidationOverridesAndCleanup()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-seq-edit-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "g9",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            });
            config.Current.SelectedDeviceId = "g9";
            config.Save();

            var vm = new MappingViewModel(config);
            int pickerRequests = 0;
            vm.RequestOpenShortcutPicker += (_, _, _) => pickerRequests++;

            // Switching from CycleVoiceInputMode clears any stale state and does not auto-open picker.
            vm.BeginEdit(RemoteButton.Right, ButtonTrigger.SingleClick);
            vm.SelectCategory(ButtonActionCategory.Custom);
            vm.SelectAction(ButtonAction.CycleVoiceInputMode);
            vm.SelectAction(ButtonAction.CustomShortcutSequence);
            Assert.Equal(0, pickerRequests);
            Assert.True(vm.ShowCustomShortcutSequenceEditor);
            Assert.False(vm.ShowCustomShortcutEditor);
            Assert.False(vm.HasSequenceFirstShortcut);
            Assert.False(vm.HasSequenceSecondShortcut);
            Assert.True(vm.ShowSequenceIncompleteHint);

            // Setting both steps and toggling delay picker works cleanly.
            vm.ApplyCustomShortcut("Ctrl+Shift+D", ButtonAction.CustomShortcutSequence, secondaryStep: false);
            vm.ApplyCustomShortcut("RAlt", ButtonAction.CustomShortcutSequence, secondaryStep: true);
            Assert.True(vm.HasSequenceFirstShortcut);
            Assert.True(vm.HasSequenceSecondShortcut);
            Assert.False(vm.ShowSequenceIncompleteHint);
            Assert.Equal(ShortcutDeliveryMode.Standard, vm.EditingConfiguredAction.DeliveryMode);

            vm.ToggleSequenceDelayEditor();
            Assert.True(vm.IsSequenceDelayExpanded);
            vm.SequenceCustomDelayInput = "-1";
            Assert.False(vm.CanApplySequenceCustomDelay);
            Assert.True(vm.IsSequenceCustomDelayInvalid);
            vm.SequenceCustomDelayInput = "5001";
            Assert.False(vm.CanApplySequenceCustomDelay);
            Assert.True(vm.IsSequenceCustomDelayInvalid);
            vm.SequenceCustomDelayInput = "abc";
            Assert.False(vm.CanApplySequenceCustomDelay);
            Assert.True(vm.IsSequenceCustomDelayInvalid);
            vm.SequenceCustomDelayInput = "120";
            Assert.True(vm.CanApplySequenceCustomDelay);
            Assert.False(vm.IsSequenceCustomDelayInvalid);
            vm.ApplySequenceCustomDelay();
            Assert.Equal(120, vm.SequenceEffectiveDelayMs);
            Assert.True(vm.IsSequenceDelayHighlighted);

            vm.SelectSequenceDelayPreset(50);
            Assert.Equal(50, vm.SequenceEffectiveDelayMs);
            vm.ApplyForm();

            // Reload preserves both steps and delay.
            var reloaded = new ConfigService(path).Current.Devices.Single().Mappings
                .Single(m => m.Button == RemoteButton.Right).GetConfiguredAction(ButtonTrigger.SingleClick);
            Assert.Equal(ButtonAction.CustomShortcutSequence, reloaded.Action);
            Assert.Equal("Ctrl+Shift+D", reloaded.Shortcut);
            Assert.Equal("RAlt", reloaded.SecondaryShortcut);
            Assert.Equal(50, reloaded.SecondaryShortcutDelayMs);

            // Per-app override tracks differences in Step 2 and delay.
            vm.AddApplicationMapping(@"C:\Apps\sequence.exe");
            vm.BeginEdit(RemoteButton.Right, ButtonTrigger.SingleClick);
            vm.SetSequenceDelayMs(200);
            vm.ApplyForm();
            Assert.True(vm.DiffersFromDefaultMapping(RemoteButton.Right, ButtonTrigger.SingleClick));
            vm.SetSequenceDelayMs(50);
            vm.ApplyForm();
            Assert.False(vm.DiffersFromDefaultMapping(RemoteButton.Right, ButtonTrigger.SingleClick));
            vm.ClearSequenceSecondShortcut();
            Assert.True(vm.ShowFormFooter);
            Assert.False(vm.CanApplyForm);
            Assert.Equal("RAlt", vm.GetConfiguredAction(RemoteButton.Right, ButtonTrigger.SingleClick).SecondaryShortcut);
            Assert.False(vm.DiffersFromDefaultMapping(RemoteButton.Right, ButtonTrigger.SingleClick));
            Assert.False(vm.HasSequenceSecondShortcut);
            Assert.True(vm.ShowSequenceIncompleteHint);
            Assert.Equal("Ctrl+Shift+D", vm.GetConfiguredAction(RemoteButton.Right, ButtonTrigger.SingleClick).Shortcut);

            vm.CancelForm();
            // Back to global scope: switching action drops stale secondary shortcut & delay.
            vm.SelectedApplicationScope = vm.ApplicationScopes[0];
            vm.BeginEdit(RemoteButton.Right, ButtonTrigger.SingleClick);
            vm.SelectCategory(ButtonActionCategory.BasicKeys);
            vm.SelectAction(ButtonAction.Escape);
            var switched = new ConfigService(path).Current.Devices.Single().Mappings
                .Single(m => m.Button == RemoteButton.Right).GetConfiguredAction(ButtonTrigger.SingleClick);
            Assert.Equal(ButtonAction.Escape, switched.Action);
            Assert.Null(switched.SecondaryShortcut);
            Assert.Null(switched.SecondaryShortcutDelayMs);

            // Clearing and resetting work as expected.
            vm.SelectCategory(ButtonActionCategory.Custom);
            vm.ApplyCustomShortcut("Ctrl+C", ButtonAction.CustomShortcutSequence, secondaryStep: false);
            vm.ApplyCustomShortcut("Ctrl+V", ButtonAction.CustomShortcutSequence, secondaryStep: true);
            vm.ClearEditingAction();
            Assert.Equal(ButtonAction.Disabled, vm.GetConfiguredAction(RemoteButton.Right, ButtonTrigger.SingleClick).Action);
            vm.ResetToDefaults();
            Assert.False(vm.IsEditorOpen);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }
}
