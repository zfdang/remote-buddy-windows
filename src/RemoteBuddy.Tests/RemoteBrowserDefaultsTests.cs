// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public class RemoteBrowserDefaultsTests
{
    [Theory]
    [InlineData(RemoteModelType.G10SProBT, RemoteButton.Mute)]
    [InlineData(RemoteModelType.XiaomiRC001, RemoteButton.Home)]
    [InlineData(RemoteModelType.XiaomiRC003, RemoteButton.Home)]
    [InlineData(RemoteModelType.T1Remote, RemoteButton.Home)]
    [InlineData(RemoteModelType.OnnVoiceRemote, RemoteButton.Home)]
    public void PresetsRespectRemoteLayoutAndInheritVoiceSwitch(RemoteModelType model, RemoteButton cycle)
    {
        var device = new RemoteDevice { ModelType = model, Mappings = RemoteDevice.CreateDefaultMappings(model) };
        Assert.True(device.SeedDefaultApplicationProfiles());
        Assert.Equal(new PresetApplication?[] { PresetApplication.Chrome, PresetApplication.Edge },
            device.ApplicationButtonProfiles.Select(p => p.Preset));
        foreach (var profile in device.ApplicationButtonProfiles)
        {
            ConfiguredButtonAction Resolve(RemoteButton button, ButtonTrigger trigger = ButtonTrigger.SingleClick) =>
                device.ResolveButtonMapping(button, profile.ExecutablePath)!.GetEffectiveAction(trigger);

            Assert.Equal(ButtonAction.CycleVoiceInputMode, Resolve(cycle, ButtonTrigger.LongPress).Action);
            Assert.Equal(cycle == RemoteButton.Mute ? ButtonAction.VolumeMute : ButtonAction.TaskView, Resolve(cycle).Action);
            if (model == RemoteModelType.T1Remote)
            {
                Assert.Equal(RemoteButton.Menu, Assert.Single(profile.Overrides).Button);
                Assert.Equal(ButtonAction.ContextMenu, Resolve(RemoteButton.Menu).Action);
                Assert.Equal("Ctrl+Shift+Tab", Resolve(RemoteButton.Menu, ButtonTrigger.DoubleClick).Shortcut);
                Assert.Equal("Ctrl+Tab", Resolve(RemoteButton.Menu, ButtonTrigger.LongPress).Shortcut);
                continue;
            }

            Assert.Equal(ButtonAction.ScrollUp, Resolve(RemoteButton.Up).Action);
            Assert.Equal(ButtonAction.ScrollDown, Resolve(RemoteButton.Down).Action);
            Assert.Equal(ButtonAction.DirectPassthrough, Resolve(RemoteButton.Left).Action);
            Assert.Equal(ButtonAction.DirectPassthrough, Resolve(RemoteButton.Right).Action);
            if (model == RemoteModelType.OnnVoiceRemote)
            {
                Assert.DoesNotContain(profile.Overrides, m => m.Button == RemoteButton.Ok);
                Assert.Equal(ButtonAction.ReturnKey, Resolve(RemoteButton.Ok).Action);
                Assert.Equal(ButtonAction.CommandReturn, Resolve(RemoteButton.Ok, ButtonTrigger.LongPress).Action);
                Assert.Equal(ButtonAction.ReturnKey, Resolve(RemoteButton.Mute).Action);
                Assert.Equal(ButtonAction.CommandReturn, Resolve(RemoteButton.Mute, ButtonTrigger.LongPress).Action);
                Assert.Equal("Ctrl+D", Resolve(RemoteButton.Bookmark).Shortcut);
                Assert.Equal("Ctrl+Shift+Tab", Resolve(RemoteButton.YouTube).Shortcut);
                Assert.Equal("Ctrl+Tab", Resolve(RemoteButton.Netflix).Shortcut);
            }
            else
            {
                Assert.DoesNotContain(profile.Overrides, m => m.Button == RemoteButton.Ok);
                Assert.Equal(ButtonAction.ReturnKey, Resolve(RemoteButton.Ok).Action);
                Assert.Equal(ButtonAction.CommandReturn, Resolve(RemoteButton.Ok, ButtonTrigger.LongPress).Action);
                if (model == RemoteModelType.G10SProBT)
                {
                    Assert.Equal(ButtonAction.Disabled, Resolve(RemoteButton.Home, ButtonTrigger.LongPress).Action);
                    continue;
                }
                Assert.Equal(ButtonAction.ContextMenu, Resolve(RemoteButton.Menu).Action);
                Assert.Equal(ButtonAction.PlayPause, Resolve(RemoteButton.LiveTv).Action);
                Assert.Equal("Ctrl+Shift+Tab", Resolve(RemoteButton.Menu, ButtonTrigger.LongPress).Shortcut);
                Assert.Equal("Ctrl+Tab", Resolve(RemoteButton.LiveTv, ButtonTrigger.LongPress).Shortcut);
            }
        }

        device.ApplicationButtonProfiles.Clear();
        Assert.False(device.SeedDefaultApplicationProfiles());
        Assert.Empty(device.ApplicationButtonProfiles);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnnKeepsReturnOnOkWhenMuteIsMissingOrCustomized(bool missing)
    {
        const RemoteModelType model = RemoteModelType.OnnVoiceRemote;
        var device = new RemoteDevice { ModelType = model, Mappings = RemoteDevice.CreateDefaultMappings(model) };
        if (missing)
            device.Mappings.RemoveAll(m => m.Button == RemoteButton.Mute);
        else
            device.Mappings.Single(m => m.Button == RemoteButton.Mute).SingleClick = new() { Action = ButtonAction.VolumeMute };
        Assert.True(device.SeedDefaultApplicationProfiles());
        Assert.Equal(2, device.ApplicationButtonProfiles.Count);
        Assert.All(device.ApplicationButtonProfiles, p => Assert.DoesNotContain(p.Overrides, m => m.Button == RemoteButton.Ok));
    }

    [Fact]
    public void AllKnownModelsLeaveOkUnassignedInBrowserPresetsAndFollowGlobalEdits()
    {
        foreach (var model in Enum.GetValues<RemoteModelType>().Where(m => m != RemoteModelType.Unknown))
        {
            var device = new RemoteDevice { ModelType = model, Mappings = RemoteDevice.CreateDefaultMappings(model) };
            device.SeedDefaultApplicationProfiles();
            foreach (var profile in device.ApplicationButtonProfiles)
            {
                Assert.DoesNotContain(profile.Overrides, m => m.Button == RemoteButton.Ok);
            }
        }

        var g9 = new RemoteDevice
        {
            ModelType = RemoteModelType.GoogleG9N9N,
            Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
        };
        g9.SeedDefaultApplicationProfiles();
        g9.Mappings.Single(m => m.Button == RemoteButton.Ok).SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Copy };
        const string chromePath = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        const string edgePath = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";
        Assert.Equal(ButtonAction.Copy, g9.ResolveButtonMapping(RemoteButton.Ok, chromePath)!.GetEffectiveAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.Copy, g9.ResolveButtonMapping(RemoteButton.Ok, edgePath)!.GetEffectiveAction(ButtonTrigger.SingleClick).Action);

        g9.ApplicationButtonProfiles.Single(p => p.Preset == PresetApplication.Chrome).Overrides.Add(new ButtonMapping
        {
            Button = RemoteButton.Ok,
            SingleClick = ConfiguredButtonAction.DirectPassthrough
        });
        Assert.Equal(ButtonAction.DirectPassthrough, g9.ResolveButtonMapping(RemoteButton.Ok, chromePath)!.GetEffectiveAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.Copy, g9.ResolveButtonMapping(RemoteButton.Ok, edgePath)!.GetEffectiveAction(ButtonTrigger.SingleClick).Action);
    }
}
