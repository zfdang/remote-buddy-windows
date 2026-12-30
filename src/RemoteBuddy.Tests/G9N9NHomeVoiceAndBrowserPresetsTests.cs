// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes.GoogleG9N9N;
using Xunit;

namespace RemoteBuddy.Tests;

public class G9N9NHomeVoiceAndBrowserPresetsTests
{
    [Fact]
    public void G9N9NHomeLongPress_CyclesVoiceInputMode()
    {
        var mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N);
        var home = mappings.Single(m => m.Button == RemoteButton.Home);
        Assert.Equal(ButtonAction.TaskView, home.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.CycleVoiceInputMode, home.GetConfiguredAction(ButtonTrigger.LongPress).Action);

        var xiaomi = RemoteDevice.CreateDefaultMappings(RemoteModelType.XiaomiRC003);
        Assert.Equal(ButtonAction.Disabled,
            xiaomi.Single(m => m.Button == RemoteButton.Home).GetConfiguredAction(ButtonTrigger.LongPress).Action);
    }

    [Fact]
    public void G9N9NMuteDefault_ReturnKeyWithCommandReturnLongPress()
    {
        var mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N);
        var mute = mappings.Single(m => m.Button == RemoteButton.Mute);
        Assert.Equal(ButtonAction.ReturnKey, mute.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.CommandReturn, mute.GetConfiguredAction(ButtonTrigger.LongPress).Action);
        Assert.Equal(ButtonAction.Disabled, mute.GetConfiguredAction(ButtonTrigger.DoubleClick).Action);

        var gy3le = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleGY3LE);
        Assert.Equal(ButtonAction.VolumeMute,
            gy3le.Single(m => m.Button == RemoteButton.Mute).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
    }

    [Theory]
    [InlineData(PresetApplication.Chrome, @"C:\Program Files\Google\Chrome\Application\chrome.exe")]
    [InlineData(PresetApplication.Chrome, @"C:\Users\me\AppData\Local\Google\Chrome\Application\chrome.exe")]
    [InlineData(PresetApplication.Edge, @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe")]
    [InlineData(PresetApplication.Edge, @"D:\Portable\msedge.exe")]
    public void DefaultBrowserProfiles_MatchByExecutableName_WithBrowserShortcuts(
        PresetApplication preset, string executablePath)
    {
        var profiles = new GoogleG9N9NRemote().CreateDefaultApplicationProfiles();
        var profile = profiles.Single(p => p.Preset == preset);
        Assert.Equal("preset", profile.GetMatchReason(executablePath, null));
        Assert.Equal("preset", profile.GetMatchReason(executablePath.ToUpperInvariant(), null));
        Assert.Null(profile.GetMatchReason(@"C:\Apps\other.exe", null));

        Assert.Equal(ButtonAction.ScrollUp, profile.Overrides.Single(o => o.Button == RemoteButton.Up).SingleClick!.Action);
        Assert.Equal(ButtonAction.ScrollDown, profile.Overrides.Single(o => o.Button == RemoteButton.Down).SingleClick!.Action);
        Assert.Equal(ButtonAction.DirectPassthrough, profile.Overrides.Single(o => o.Button == RemoteButton.Ok).SingleClick!.Action);
        Assert.Equal(ButtonAction.DirectPassthrough, profile.Overrides.Single(o => o.Button == RemoteButton.Left).SingleClick!.Action);
        Assert.Equal(ButtonAction.DirectPassthrough, profile.Overrides.Single(o => o.Button == RemoteButton.Right).SingleClick!.Action);

        var youtube = profile.Overrides.Single(o => o.Button == RemoteButton.YouTube);
        Assert.Equal(ButtonAction.CustomShortcut, youtube.SingleClick!.Action);
        Assert.Equal("Ctrl+Shift+Tab", youtube.SingleClick.Shortcut);
        Assert.Equal(ButtonAction.Refresh, youtube.LongPress!.Action);

        var netflix = profile.Overrides.Single(o => o.Button == RemoteButton.Netflix);
        Assert.Equal(ButtonAction.CustomShortcut, netflix.SingleClick!.Action);
        Assert.Equal("Ctrl+Tab", netflix.SingleClick.Shortcut);
        Assert.Equal(ButtonAction.CloseWindow, netflix.LongPress!.Action);
    }

    [Fact]
    public void SeedDefaultApplicationProfiles_RespectsCustomButtonsAndExistingProfiles()
    {
        var device = new RemoteDevice { ModelType = RemoteModelType.GoogleG9N9N };
        device.Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N);
        device.Mappings.Single(m => m.Button == RemoteButton.YouTube).SingleClick =
            new ConfiguredButtonAction { Action = ButtonAction.Copy };

        Assert.True(device.SeedDefaultApplicationProfiles());
        Assert.Equal(2, device.ApplicationButtonProfiles.Count);
        Assert.Contains("Chrome", device.SeededDefaultApplicationProfiles);
        Assert.Contains("Edge", device.SeededDefaultApplicationProfiles);

        var chrome = device.ApplicationButtonProfiles.Single(p => p.Preset == PresetApplication.Chrome);
        Assert.DoesNotContain(chrome.Overrides, o => o.Button == RemoteButton.YouTube);
        Assert.Equal(ButtonAction.CloseWindow,
            chrome.Overrides.Single(o => o.Button == RemoteButton.Netflix).LongPress!.Action);

        Assert.False(device.SeedDefaultApplicationProfiles());
        device.ApplicationButtonProfiles.Remove(chrome);
        Assert.False(device.SeedDefaultApplicationProfiles());
        Assert.DoesNotContain(device.ApplicationButtonProfiles, p => p.Preset == PresetApplication.Chrome);
    }

    [Fact]
    public void ConfigServiceLoad_SeedsBrowserProfilesForG9N9N()
    {
        string file = Path.Combine(Path.GetTempPath(), $"rb-g9n9n-browser-presets-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(file);
            config.Update(settings =>
            {
                settings.Devices =
                [
                    new RemoteDevice
                    {
                        Id = "g9n9n",
                        ModelType = RemoteModelType.GoogleG9N9N,
                        Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
                    }
                ];
            });
            var saved = config.Current.Devices.Single();
            saved.ApplicationButtonProfiles.Clear();
            saved.SeededDefaultApplicationProfiles.Clear();
            config.Update(_ => { }, save: true);

            var reloaded = new ConfigService(file).Current.Devices.Single();
            Assert.Equal(new PresetApplication?[] { PresetApplication.Chrome, PresetApplication.Edge },
                reloaded.ApplicationButtonProfiles.Select(p => p.Preset).ToArray());
        }
        finally
        {
            File.Delete(file);
            File.Delete(file + ".bak");
        }
    }
}
