// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public sealed class GoogleBrowserPresetTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("rb-browser-").FullName;
    private const string Chrome = @"C:\Apps\Chrome\chrome.exe";
    private const string Edge = @"C:\Apps\Edge\msedge.exe";
    private ConfigService Open() => new(Path.Combine(_dir, "config.json"), () => [Chrome, Edge]);

    [Theory]
    [InlineData(RemoteModelType.GoogleG9N9N)]
    [InlineData(RemoteModelType.GoogleGY3LE)]
    public void WizardSeedsBrowserMappingsWithoutChangingGlobalDefaults(RemoteModelType model)
    {
        var config = Open();
        var device = new RemoteDevice { Id = "google", ModelType = model, Mappings = RemoteDevice.CreateDefaultMappings(model) };
        Assert.True(config.TrySaveOnboarding(null, device, true, out var saved));
        Assert.Equal(2, saved!.ApplicationButtonProfiles.Count);

        var restored = Assert.Single(Open().Current.Devices);
        foreach (var path in new[] { Chrome, Edge })
        {
            ConfiguredButtonAction Action(RemoteButton key, ButtonTrigger gesture = ButtonTrigger.SingleClick) =>
                restored.ResolveButtonMapping(key, path)!.GetEffectiveAction(gesture);
            Assert.Equal(ButtonAction.ScrollUp, Action(RemoteButton.Up).Action);
            Assert.Equal(ButtonAction.ScrollDown, Action(RemoteButton.Down).Action);
            Assert.Equal(ButtonAction.DirectPassthrough, Action(RemoteButton.Left).Action);
            Assert.Equal(ButtonAction.DirectPassthrough, Action(RemoteButton.Right).Action);
            Assert.Equal(ButtonAction.DirectPassthrough, Action(RemoteButton.Ok).Action);
            Assert.Equal(0x2C, ButtonActionCatalog.ResolveDirectPassthroughKeyUsage(RemoteButton.Ok, Action(RemoteButton.Ok)));
            Assert.Equal("Ctrl+Shift+Tab", Action(RemoteButton.YouTube).Shortcut);
            Assert.Equal(ButtonAction.Refresh, Action(RemoteButton.YouTube, ButtonTrigger.LongPress).Action);
            Assert.Equal("Ctrl+Tab", Action(RemoteButton.Netflix).Shortcut);
            Assert.Equal(ButtonAction.CloseWindow, Action(RemoteButton.Netflix, ButtonTrigger.LongPress).Action);
        }
        var global = restored.ResolveButtonMapping(RemoteButton.Ok, @"C:\Other\chrome.exe")!;
        Assert.Equal(ButtonAction.ReturnKey, global.GetEffectiveAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.CommandReturn, global.GetEffectiveAction(ButtonTrigger.LongPress).Action);
    }

    [Fact]
    public void ReconnectDoesNotRecreateDeletedProfilesOrSeedOtherDevices()
    {
        var config = Open();
        var device = config.UpsertDevice(new RemoteDevice { Id = "google", ModelType = RemoteModelType.GoogleG9N9N });
        Assert.Equal(2, device.ApplicationButtonProfiles.Count);
        config.Update(_ => device.ApplicationButtonProfiles.Clear());
        var reloaded = Open();
        var again = reloaded.UpsertDevice(new RemoteDevice { Id = "google", ModelType = RemoteModelType.GoogleG9N9N });
        Assert.Empty(again.ApplicationButtonProfiles);
        Assert.Empty(reloaded.UpsertDevice(new RemoteDevice { Id = "other", ModelType = RemoteModelType.G10SProBT }).ApplicationButtonProfiles);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
