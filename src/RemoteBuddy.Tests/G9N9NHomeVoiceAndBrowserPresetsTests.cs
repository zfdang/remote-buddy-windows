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
        Assert.Equal(ButtonAction.CycleVoiceInputMode,
            xiaomi.Single(m => m.Button == RemoteButton.Home).GetConfiguredAction(ButtonTrigger.LongPress).Action);
    }

    [Fact]
    public void G9N9NMuteDefault_ReturnKeyWithCommandReturnLongPress()
    {
        var mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N);
        var ok = mappings.Single(m => m.Button == RemoteButton.Ok);
        Assert.Equal(ButtonAction.OpenShortcutWheel, ok.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.ReturnKey, ok.GetConfiguredAction(ButtonTrigger.LongPress).Action);
        Assert.Equal(ButtonAction.Disabled, ok.GetConfiguredAction(ButtonTrigger.DoubleClick).Action);

        var mute = mappings.Single(m => m.Button == RemoteButton.Mute);
        Assert.Equal(ButtonAction.ReturnKey, mute.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.CommandReturn, mute.GetConfiguredAction(ButtonTrigger.LongPress).Action);
        Assert.Equal(ButtonAction.Disabled, mute.GetConfiguredAction(ButtonTrigger.DoubleClick).Action);

        var gy3le = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleGY3LE);
        Assert.Equal(ButtonAction.VolumeMute,
            gy3le.Single(m => m.Button == RemoteButton.Mute).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
    }

    [Fact]
    public void UnknownToG9N9NRefinement_ReplacesProvisionalDefaultsAndPreservesCustomizations()
    {
        var device = new RemoteDevice
        {
            Id = "unknown-g9",
            ModelType = RemoteModelType.Unknown,
            Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.Unknown)
        };
        device.Mappings.Single(m => m.Button == RemoteButton.Ok)
            .SetConfiguredAction(ButtonTrigger.DoubleClick, new ConfiguredButtonAction { Action = ButtonAction.Copy });

        Assert.True(device.ApplyModelTypeChange(RemoteModelType.GoogleG9N9N));

        var ok = device.Mappings.Single(m => m.Button == RemoteButton.Ok);
        Assert.Equal(ButtonAction.OpenShortcutWheel, ok.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.ReturnKey, ok.GetConfiguredAction(ButtonTrigger.LongPress).Action);
        Assert.Equal(ButtonAction.Copy, ok.GetConfiguredAction(ButtonTrigger.DoubleClick).Action);

        var mute = device.Mappings.Single(m => m.Button == RemoteButton.Mute);
        Assert.Equal(ButtonAction.ReturnKey, mute.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.CommandReturn, mute.GetConfiguredAction(ButtonTrigger.LongPress).Action);
    }

    [Fact]
    public void UnknownToG9N9NRefinement_HandlesDuplicateButtonMappingsWithoutThrowing()
    {
        var mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.Unknown);
        mappings.Single(m => m.Button == RemoteButton.Ok)
            .SetConfiguredAction(ButtonTrigger.DoubleClick, new ConfiguredButtonAction { Action = ButtonAction.Copy });
        mappings.Add(new ButtonMapping
        {
            Button = RemoteButton.Ok,
            DoubleClick = new ConfiguredButtonAction { Action = ButtonAction.Paste }
        });

        var device = new RemoteDevice
        {
            Id = "unknown-g9-dup",
            ModelType = RemoteModelType.Unknown,
            Mappings = mappings
        };

        Assert.True(device.ApplyModelTypeChange(RemoteModelType.GoogleG9N9N));

        var ok = device.Mappings.Single(m => m.Button == RemoteButton.Ok);
        Assert.Equal(ButtonAction.OpenShortcutWheel, ok.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.ReturnKey, ok.GetConfiguredAction(ButtonTrigger.LongPress).Action);
        Assert.Equal(ButtonAction.Copy, ok.GetConfiguredAction(ButtonTrigger.DoubleClick).Action);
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
        Assert.DoesNotContain(profile.Overrides, o => o.Button == RemoteButton.Ok);
        Assert.Equal(ButtonAction.DirectPassthrough, profile.Overrides.Single(o => o.Button == RemoteButton.Left).SingleClick!.Action);
        Assert.Equal(ButtonAction.DirectPassthrough, profile.Overrides.Single(o => o.Button == RemoteButton.Right).SingleClick!.Action);

        var device = new RemoteDevice
        {
            ModelType = RemoteModelType.GoogleG9N9N,
            Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
        };
        device.SeedDefaultApplicationProfiles();
        var resolvedOk = device.ResolveButtonMapping(RemoteButton.Ok, executablePath)!;
        Assert.Equal(ButtonAction.OpenShortcutWheel, resolvedOk.GetEffectiveAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.ReturnKey, resolvedOk.GetEffectiveAction(ButtonTrigger.LongPress).Action);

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

    [Fact]
    public void ConfigServiceLoad_PersistsSeededMarkersAndDoesNotReseedDeletedProfile()
    {
        string file = Path.Combine(Path.GetTempPath(), $"rb-g9n9n-reseed-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(file, """
            {
              "Version": 2,
              "Devices": [
                {
                  "Id": "g9n9n",
                  "ModelType": "GoogleG9N9N"
                }
              ]
            }
            """);

            var config = new ConfigService(file);
            Assert.False(File.Exists(file + ".v1.bak"));
            Assert.Contains("Chrome", File.ReadAllText(file));
            Assert.Contains("SeededDefaultApplicationProfiles", File.ReadAllText(file));

            config.Update(settings =>
            {
                var dev = settings.Devices.Single();
                dev.ApplicationButtonProfiles.RemoveAll(p => p.Preset == PresetApplication.Chrome);
            }, save: true);

            var reloaded = new ConfigService(file).Current.Devices.Single();
            Assert.Contains("Chrome", reloaded.SeededDefaultApplicationProfiles);
            Assert.DoesNotContain(reloaded.ApplicationButtonProfiles, p => p.Preset == PresetApplication.Chrome);
            Assert.Single(reloaded.ApplicationButtonProfiles, p => p.Preset == PresetApplication.Edge);
        }
        finally
        {
            File.Delete(file);
            File.Delete(file + ".bak");
            File.Delete(file + ".v1.bak");
        }
    }

    [Fact]
    public void SeedDefaultApplicationProfiles_RespectsCustomizedLongPressAndDoubleClick()
    {
        var device = new RemoteDevice
        {
            ModelType = RemoteModelType.GoogleG9N9N,
            Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
        };
        device.Mappings.Single(m => m.Button == RemoteButton.YouTube).LongPress =
            new ConfiguredButtonAction { Action = ButtonAction.Copy };
        device.Mappings.Single(m => m.Button == RemoteButton.Netflix).DoubleClick =
            new ConfiguredButtonAction { Action = ButtonAction.Paste };

        Assert.True(device.SeedDefaultApplicationProfiles());
        var chrome = device.ApplicationButtonProfiles.Single(p => p.Preset == PresetApplication.Chrome);
        Assert.DoesNotContain(chrome.Overrides, o => o.Button == RemoteButton.YouTube);
        Assert.DoesNotContain(chrome.Overrides, o => o.Button == RemoteButton.Netflix);
        Assert.Contains(chrome.Overrides, o => o.Button == RemoteButton.Up);
    }

    [Fact]
    public void SeedDefaultApplicationProfiles_DoesNotDuplicateExistingCustomPathBrowserProfile()
    {
        var device = new RemoteDevice
        {
            ModelType = RemoteModelType.GoogleG9N9N,
            Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N),
            ApplicationButtonProfiles =
            [
                new ApplicationButtonProfile
                {
                    ExecutablePath = @"C:\Apps\chrome.exe",
                    Overrides =
                    [
                        new ButtonMapping
                        {
                            Button = RemoteButton.Home,
                            SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Copy }
                        }
                    ]
                }
            ]
        };

        Assert.True(device.SeedDefaultApplicationProfiles());
        Assert.Equal(2, device.ApplicationButtonProfiles.Count);
        var chrome = Assert.Single(device.ApplicationButtonProfiles,
            p => p.ExecutablePath.EndsWith("chrome.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(@"C:\Apps\chrome.exe", chrome.ExecutablePath);
        Assert.Single(chrome.Overrides, o => o.Button == RemoteButton.Home);
        Assert.Single(device.ApplicationButtonProfiles, p => p.Preset == PresetApplication.Edge);
    }

    [Fact]
    public void MappingBackupPlanImport_PreservesPresetOnExistingSeededBrowserProfile()
    {
        var source = new RemoteDevice
        {
            Id = "g9n9n-src",
            ModelType = RemoteModelType.GoogleG9N9N,
            Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
        };
        source.SeedDefaultApplicationProfiles();

        var export = MappingBackupCodec.Export(source, customApplications: null);
        var decoded = SettingsBackupCodec.Decode(export.Data, BackupKind.Mappings, RemoteModelType.GoogleG9N9N);

        var target = new RemoteDevice
        {
            Id = "g9n9n-dst",
            ModelType = RemoteModelType.GoogleG9N9N,
            Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
        };
        target.SeedDefaultApplicationProfiles();

        var plan = MappingBackupCodec.PlanImport(target, existingCustomApplications: null, decoded, installedApplications: null);
        var importedChrome = Assert.Single(plan.SelectedApplicationProfiles,
            p => p.ExecutablePath.EndsWith("chrome.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(PresetApplication.Chrome, importedChrome.Preset);
    }
}
