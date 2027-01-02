// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public class ConfigServiceTests : IDisposable
{
    [Theory]
    [InlineData(ColorMode.System)]
    [InlineData(ColorMode.Light)]
    [InlineData(ColorMode.Dark)]
    public void ColorModeDefaultsToSystemAndPersistsAcrossLoad(ColorMode selected)
    {
        string file = Path.Combine(Path.GetTempPath(), $"remote-buddy-color-mode-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(file, "{}");
            var config = new ConfigService(file);
            Assert.Equal(ColorMode.System, config.Current.ColorMode);
            config.Update(value => value.ColorMode = selected);
            Assert.Equal(selected, new ConfigService(file).Current.ColorMode);
        }
        finally
        {
            File.Delete(file);
            File.Delete(file + ".bak");
        }
    }

    [Theory]
    [InlineData(ColorMode.System, true, true)]
    [InlineData(ColorMode.System, false, false)]
    [InlineData(ColorMode.Light, false, true)]
    [InlineData(ColorMode.Dark, true, false)]
    public void ResolveColorModeUsesSystemOnlyForSystemPreference(ColorMode selected, bool systemLight, bool expected)
    {
        Assert.Equal(expected, RemoteBuddy.App.Resources.UiTheme.ResolveLight(selected, systemLight));
    }

    private readonly string _tempDir;

    public ConfigServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "VIB_ConfigTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }
        catch { }
    }

    [Fact]
    public void Load_InitializesDefault_WhenFileDoesNotExist()
    {
        string path = Path.Combine(_tempDir, "config.json");
        var service = new ConfigService(path);

        Assert.NotNull(service.Current);
        Assert.False(service.Current.HasCompletedOnboarding);
        Assert.Empty(service.Current.Devices);
        Assert.Equal(5, service.Current.VoiceAutoStopMinutes);
        Assert.False(service.Current.HideAllActionFeedback);
        Assert.True(service.Current.HideSuccessActionFeedback);
    }

    [Fact]
    public void ActionFeedbackSettings_PersistAcrossReloadAndDefaultForLegacyConfigs()
    {
        string path = Path.Combine(_tempDir, "feedback-settings.json");
        var service = new ConfigService(path);
        service.Update(cfg =>
        {
            cfg.HideAllActionFeedback = true;
            cfg.HideSuccessActionFeedback = false;
        });

        var reloaded = new ConfigService(path).Current;
        Assert.True(reloaded.HideAllActionFeedback);
        Assert.False(reloaded.HideSuccessActionFeedback);

        string legacyPath = Path.Combine(_tempDir, "legacy-config.json");
        File.WriteAllText(legacyPath, """{"Version":1,"Language":"zh-CN"}""");
        var legacy = new ConfigService(legacyPath).Current;
        Assert.False(legacy.HideAllActionFeedback);
        Assert.True(legacy.HideSuccessActionFeedback);
    }

    [Fact]
    public void SaveFailure_ChangesOnlyOnWriteResultsAndKeepsPendingSettingsForRetry()
    {
        string path = Path.Combine(_tempDir, "blocked-config.json");
        Directory.CreateDirectory(path);
        var config = new ConfigService(path);
        var observedFailures = new List<bool>();
        config.SaveFailureChanged += () => observedFailures.Add(config.HasSaveFailure);

        config.Update(settings => settings.VoiceAutoStopMinutes = 15);
        Assert.True(config.HasSaveFailure);
        Assert.False(config.Save());
        config.UpsertDevice(new RemoteDevice { Id = "remote" }, save: false);
        Assert.Equal([true], observedFailures);

        Directory.Delete(path);
        Assert.True(config.Save());
        Assert.False(config.HasSaveFailure);
        Assert.Equal([true, false], observedFailures);
        var reloaded = new ConfigService(path).Current;
        Assert.Equal(15, reloaded.VoiceAutoStopMinutes);
        Assert.Equal("remote", Assert.Single(reloaded.Devices).Id);
    }

    [Theory]
    [InlineData(3, 3)]
    [InlineData(15, 15)]
    [InlineData(30, 30)]
    [InlineData(0, 5)]
    [InlineData(7, 5)]
    public void VoiceAutoStopMinutesPersistsSupportedValues(int configured, int expected)
    {
        string path = Path.Combine(_tempDir, "voice-limit.json");
        var config = new ConfigService(path);
        config.Update(settings => settings.VoiceAutoStopMinutes = configured);

        Assert.Equal(expected, new ConfigService(path).Current.VoiceAutoStopMinutes);
    }

    [Fact]
    public void PerApplicationMappingPersistsOnlyOverriddenTriggersOnItsRemote()
    {
        const string executable = @"C:\Program Files\Browser\browser.exe";
        var inherited = new ButtonMapping
        {
            Button = RemoteButton.Home,
            SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Refresh },
            DoubleClick = new ConfiguredButtonAction { Action = ButtonAction.Copy }
        };
        var edited = inherited.Clone();
        edited.DoubleClick = ConfiguredButtonAction.Disabled;
        var profile = new ApplicationButtonProfile { ExecutablePath = executable };
        profile.SaveButton(inherited, edited);
        string path = Path.Combine(_tempDir, "application-mapping.json");
        var config = new ConfigService(path);
        config.Update(settings => settings.Devices =
        [
            new()
            {
                Id = "first",
                Mappings = [inherited, new() { Button = RemoteButton.VolumeUp }],
                ApplicationButtonProfiles = [profile]
            },
            new() { Id = "second", Mappings = [inherited.Clone()] }
        ]);

        var devices = new ConfigService(path).Current.Devices;
        var first = devices.Single(device => device.Id == "first");
        var second = devices.Single(device => device.Id == "second");
        Assert.Null(Assert.Single(Assert.Single(first.ApplicationButtonProfiles).Overrides).SingleClick);
        var mapped = first.ResolveButtonMapping(RemoteButton.Home, executable.ToUpperInvariant(), out bool usesOverride)!;
        Assert.True(usesOverride);
        Assert.Equal(ButtonAction.Refresh, mapped.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.Disabled, mapped.GetConfiguredAction(ButtonTrigger.DoubleClick).Action);
        Assert.Equal(ButtonAction.Copy, first.ResolveButtonMapping(RemoteButton.Home, @"C:\Other\browser.exe", out usesOverride)!.GetConfiguredAction(ButtonTrigger.DoubleClick).Action);
        Assert.False(usesOverride);
        Assert.Same(first.Mappings.Single(mapping => mapping.Button == RemoteButton.VolumeUp),
            first.ResolveButtonMapping(RemoteButton.VolumeUp, executable, out usesOverride));
        Assert.False(usesOverride);
        Assert.Equal(ButtonAction.Copy, second.ResolveButtonMapping(RemoteButton.Home, executable)!.GetConfiguredAction(ButtonTrigger.DoubleClick).Action);
    }

    [Fact]
    public void SaveAndLoad_PersistsAllProperties()
    {
        string path = Path.Combine(_tempDir, "config.json");
        var service = new ConfigService(path);

        service.Current.HasCompletedOnboarding = true;
        service.Current.SelectedDeviceId = "DEV_001";
        service.Current.Devices.Add(new RemoteDevice
        {
            Id = "DEV_001",
            Name = "Living Room Remote",
            BluetoothAddress = 0xAABBCCDDEEFF,
            ModelType = RemoteModelType.XiaomiRC001
        });
        service.Current.InputTool.Tool = TargetInputTool.WeChatInput;
        service.Current.InputTool.Shortcut = "Ctrl + Win";

        service.Save();

        var reloaded = new ConfigService(path);
        Assert.True(reloaded.Current.HasCompletedOnboarding);
        Assert.Equal("DEV_001", reloaded.Current.SelectedDeviceId);
        Assert.Single(reloaded.Current.Devices);
        Assert.Equal(RemoteModelType.XiaomiRC001, reloaded.Current.Devices[0].ModelType);
        Assert.Equal(TargetInputTool.WeChatInput, reloaded.Current.InputTool.Tool);
        Assert.Equal("Ctrl + Win", reloaded.Current.InputTool.Shortcut);
    }

    [Fact]
    public void Load_RestoresFromBackup_WhenMainConfigIsCorrupted()
    {
        string path = Path.Combine(_tempDir, "config.json");
        var service = new ConfigService(path);

        service.Current.HasCompletedOnboarding = true;
        service.Current.SelectedDeviceId = "ORIGINAL_VALID_ID";
        service.Save(); // Generates config.json and backup

        // Corrupt main config.json
        File.WriteAllText(path, "{ corrupt_json: [ incomplete");

        var recoveredService = new ConfigService(path);
        Assert.True(recoveredService.Current.HasCompletedOnboarding);
        Assert.Equal("ORIGINAL_VALID_ID", recoveredService.Current.SelectedDeviceId);
    }

    [Fact]
    public void Load_PreservesCorruptFileAsTimestampedBackup_WhenNoValidBackupExists()
    {
        string path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, "THIS IS INVALID NOT JSON");

        var service = new ConfigService(path);

        // Fallback to default
        Assert.NotNull(service.Current);
        Assert.False(service.Current.HasCompletedOnboarding);

        // The corrupt file must have been preserved for diagnostics
        var corruptFiles = Directory.GetFiles(_tempDir, "config.json.corrupt.*");
        Assert.Single(corruptFiles);
        Assert.Equal("THIS IS INVALID NOT JSON", File.ReadAllText(corruptFiles[0]));
    }

    [Fact]
    public void Save_OmitsRuntimeAndComputedPropertiesFromJson()
    {
        string path = Path.Combine(_tempDir, "config.json");
        var service = new ConfigService(path);
        var device = new RemoteDevice
        {
            Id = "DEV_SANITIZED",
            Name = "Chromecast",
            BluetoothAddress = 0x112233445566,
            ModelType = RemoteModelType.GoogleG9N9N,
            IsConnected = true,
            BatteryLevel = 92,
            HidDevicePath = @"\\?\hid#test",
            HidUsagePage = 0x0C,
            HidUsage = 0x01,
            HidReportLength = 3,
            HidCaptureStatus = "Ready",
            HardwareInformation = new RemoteDeviceInformation(0x112233445566, null, "Chromecast", "G9N9N", null)
        };
        service.Current.Devices.Add(device);
        service.Save();

        string json = File.ReadAllText(path);
        foreach (string forbidden in new[]
        {
            "IsConnected", "BatteryLevel", "HardwareInformation",
            "HidDevicePath", "HidUsagePage", "HidUsage", "HidReportLength", "HidCaptureStatus",
            "HasHidInfo", "HidSpecSummary", "IsG9N9N", "IsT1", "IsG10SProBT", "IsGoogleTVG10", "IsXiaomi",
            "FormattedAddress", "ModelDisplayName", "IllustrationSource",
            "HasCustomName", "DefaultDisplayName", "DisplayName", "CardSubtitle", "CardSubtitleToolTip", "EditAliasAccessibilityName",
            "VoiceModeHelp", "IsSmartToggleMode", "IsHoldToTalkMode"
        })
        {
            Assert.DoesNotContain($"\"{forbidden}\"", json);
        }

        foreach (string expected in new[]
        {
            "\"Id\"", "\"BluetoothAddress\"", "\"Name\"", "\"ModelType\"", "\"Gain\"", "\"VoiceButtonMode\"", "\"Mappings\""
        })
        {
            Assert.Contains(expected, json);
        }
    }

    [Fact]
    public async Task Save_WithConcurrentUpdates_DoesNotThrowCollectionModified()
    {
        string path = Path.Combine(_tempDir, "config.json");
        var service = new ConfigService(path);

        var writer = Task.Run(() =>
        {
            for (int i = 0; i < 60; i++)
            {
                int idx = i;
                service.Update(cfg =>
                {
                    if (cfg.Devices.Count > 5) cfg.Devices.RemoveAt(0);
                    cfg.Devices.Add(new RemoteDevice
                    {
                        Id = $"dev_{idx}",
                        Name = $"Remote {idx}",
                        BluetoothAddress = (ulong)(0x1000 + idx),
                        ModelType = RemoteModelType.GoogleG9N9N,
                        Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
                    });
                    cfg.SelectedDeviceId = $"dev_{idx}";
                }, save: false);
            }
        });

        var saver = Task.Run(() =>
        {
            for (int i = 0; i < 60; i++)
            {
                service.Save();
            }
        });

        await Task.WhenAll(writer, saver);
        service.Save();

        var reloaded = new ConfigService(path);
        Assert.NotNull(reloaded.Current);
        Assert.NotEmpty(reloaded.Current.Devices);
    }

    [Fact]
    public void UpsertDevice_DeduplicatesByPhysicalBluetoothAddress_AndPreservesMappings()
    {
        string path = Path.Combine(_tempDir, "config.json");
        var service = new ConfigService(path);

        var customMappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N);
        customMappings.Single(m => m.Button == RemoteButton.Home).SetConfiguredAction(
            ButtonTrigger.SingleClick,
            new ConfiguredButtonAction { Action = ButtonAction.CustomShortcut, Shortcut = "Ctrl+Alt+H" });

        var first = new RemoteDevice
        {
            Id = "4754514C6FCC",
            Name = "Chromecast",
            BluetoothAddress = 0x4754514C6FCC,
            ModelType = RemoteModelType.GoogleG9N9N,
            Mappings = customMappings
        };
        service.UpsertDevice(first);

        var duplicateIdEntry = new RemoteDevice
        {
            Id = "bt_4754514C6FCC",
            Name = "Chromecast Remote",
            BluetoothAddress = 0x4754514C6FCC,
            ModelType = RemoteModelType.GoogleG9N9N,
            Mappings = []
        };
        var canonical = service.UpsertDevice(duplicateIdEntry);

        Assert.Single(service.Current.Devices);
        Assert.Equal("4754514C6FCC", canonical.Id);
        Assert.Equal("Chromecast Remote", canonical.Name);
        Assert.Equal("Ctrl+Alt+H", canonical.Mappings.Single(m => m.Button == RemoteButton.Home).GetConfiguredAction(ButtonTrigger.SingleClick).Shortcut);

        var reloaded = new ConfigService(path);
        Assert.Single(reloaded.Current.Devices);
        Assert.Equal("Ctrl+Alt+H", reloaded.Current.Devices[0].Mappings.Single(m => m.Button == RemoteButton.Home).GetConfiguredAction(ButtonTrigger.SingleClick).Shortcut);
    }

    [Fact]
    public void Load_UpgradesLegacyV1Config_DiscardingOldButtonMappings()
    {
        string path = Path.Combine(_tempDir, "legacy-config.json");
        File.WriteAllText(path, """
        {
          "Version": 1,
          "SelectedDeviceId": "DEV1",
          "Devices": [
            {
              "Id": "DEV1",
              "BluetoothAddress": 123456,
              "Name": "Legacy Remote",
              "ModelType": "GoogleG9N9N",
              "Mappings": [
                {
                  "Button": "Home",
                  "ClickAction": "KeyboardShortcut",
                  "ClickShortcut": "Win+Tab",
                  "DoubleClickAction": "TextSnippet",
                  "DoubleClickText": "你好",
                  "LongPressAction": "MediaControl",
                  "LongPressMedia": "PlayPause"
                },
                {
                  "Button": "Power",
                  "ClickAction": "KeyboardShortcut",
                  "ClickShortcut": "Ctrl+Alt+P",
                  "LongPressAction": "ContinuousRepeat"
                }
              ]
            }
          ]
        }
        """);

        var service = new ConfigService(path);
        var dev = Assert.Single(service.Current.Devices);
        var home = dev.Mappings.Single(m => m.Button == RemoteButton.Home);
        Assert.Equal(2, service.Current.Version);
        Assert.Equal(ButtonAction.TaskView, home.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.Disabled, home.GetConfiguredAction(ButtonTrigger.DoubleClick).Action);
        Assert.Equal(ButtonAction.CycleVoiceInputMode, home.GetConfiguredAction(ButtonTrigger.LongPress).Action);

        var power = dev.Mappings.Single(m => m.Button == RemoteButton.Power);
        Assert.Equal(ButtonAction.DeleteBackward, power.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.NotEqual(ButtonAction.CustomShortcut, power.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.RepeatSingleClick, power.GetConfiguredAction(ButtonTrigger.LongPress).Action);

        service.Save();
        string savedJson = File.ReadAllText(path);
        Assert.DoesNotContain("ClickAction", savedJson);
        Assert.DoesNotContain("Ctrl+Alt+P", savedJson);
        Assert.Contains("SingleClick", savedJson);

        string backupPath = path + ".v1.bak";
        Assert.True(File.Exists(backupPath));
        string backupJson = File.ReadAllText(backupPath);
        Assert.Contains("ClickAction", backupJson);
        Assert.Contains("Ctrl+Alt+P", backupJson);

        // Subsequent reloads must not overwrite the original v1 backup.
        _ = new ConfigService(path);
        Assert.Equal(backupJson, File.ReadAllText(backupPath));
    }

    [Fact]
    public void Load_DeduplicatesExistingDuplicatePhysicalAddressesInConfigJson()
    {
        string path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, """
        {
          "Version": 1,
          "SelectedDeviceId": "bt_4754514C6FCC",
          "Devices": [
            {
              "Id": "4754514C6FCC",
              "BluetoothAddress": 78427466788812,
              "Name": "Chromecast Remote",
              "ModelType": "GoogleG9N9N"
            },
            {
              "Id": "bt_4754514C6FCC",
              "BluetoothAddress": 78427466788812,
              "Name": "Chromecast Remote",
              "ModelType": "GoogleG9N9N"
            },
            {
              "Id": "C05D39F86E0C",
              "BluetoothAddress": 211506637073932,
              "Name": "MI RC",
              "ModelType": "XiaomiRC003"
            }
          ]
        }
        """);

        var service = new ConfigService(path);
        Assert.Equal(2, service.Current.Devices.Count);
        Assert.Contains(service.Current.Devices, d => d.Id == "bt_4754514C6FCC");
        Assert.Contains(service.Current.Devices, d => d.Id == "C05D39F86E0C");
    }

    [Fact]
    public void GetSnapshotAndRead_ReturnIsolatedSnapshotAndSynchronizedValues()
    {
        string path = Path.Combine(_tempDir, "snapshot-config.json");
        var service = new ConfigService(path);
        service.Update(cfg =>
        {
            cfg.VoiceAutoStopMinutes = 15;
            cfg.InputTool.Shortcut = "Ctrl+Alt+V";
            cfg.Devices.Add(new RemoteDevice
            {
                Id = "DEV_SNAP",
                Name = "Living Room",
                BluetoothAddress = 0x112233445566,
                ModelType = RemoteModelType.GoogleG9N9N
            });
        }, save: false);

        var snapshot = service.GetSnapshot();
        Assert.NotSame(service.Current, snapshot);
        Assert.Equal(15, snapshot.VoiceAutoStopMinutes);
        Assert.Equal("Ctrl+Alt+V", snapshot.InputTool.Shortcut);
        Assert.Single(snapshot.Devices);

        snapshot.VoiceAutoStopMinutes = 30;
        snapshot.InputTool.Shortcut = "F1";
        snapshot.Devices[0].Name = "Mutated";

        Assert.Equal(15, service.Read(c => c.VoiceAutoStopMinutes));
        Assert.Equal("Ctrl+Alt+V", service.Read(c => c.InputTool.Shortcut));
        Assert.Equal("Living Room", service.Read(c => c.Devices[0].Name));
    }

    [Fact]
    public void CustomShortcutDeliveryMode_NormalizesLegacyDeliveryModeAndOmitsItFromJson()
    {
        string path = Path.Combine(_tempDir, "usbip-delivery.json");
        var service = new ConfigService(path);
        var device = new RemoteDevice
        {
            Id = "g9",
            Name = "Chromecast Remote",
            BluetoothAddress = 0x112233445566,
            ModelType = RemoteModelType.GoogleG9N9N,
            Mappings =
            [
                new ButtonMapping
                {
                    Button = RemoteButton.YouTube,
                    SingleClick = new ConfiguredButtonAction
                    {
                        Action = ButtonAction.CustomShortcut,
                        Shortcut = "Ctrl+Alt+O",
                        DeliveryMode = ShortcutDeliveryMode.UsbIpKeyboard
                    },
                    DoubleClick = new ConfiguredButtonAction
                    {
                        Action = ButtonAction.CustomShortcut,
                        Shortcut = "Ctrl+K",
                        DeliveryMode = ShortcutDeliveryMode.Standard
                    }
                }
            ]
        };
        service.Current.Devices.Add(device);
        service.Save();

        string json = File.ReadAllText(path);
        Assert.DoesNotContain("\"DeliveryMode\"", json);

        var reloaded = new ConfigService(path).Current;
        var mapping = reloaded.Devices.Single().Mappings.Single(m => m.Button == RemoteButton.YouTube);
        Assert.Equal("Ctrl+Alt+O", mapping.GetConfiguredAction(ButtonTrigger.SingleClick).Shortcut);
        Assert.Equal(ShortcutDeliveryMode.Standard, mapping.GetConfiguredAction(ButtonTrigger.SingleClick).DeliveryMode);
        Assert.Equal(ShortcutDeliveryMode.Standard, mapping.GetConfiguredAction(ButtonTrigger.DoubleClick).DeliveryMode);

        // Non-CustomShortcut actions carrying DeliveryMode in JSON are normalized back to Standard on load.
        string dirtyPath = Path.Combine(_tempDir, "usbip-dirty.json");
        File.WriteAllText(dirtyPath, """
        {
          "Version": 2,
          "Devices": [
            {
              "Id": "g9",
              "BluetoothAddress": 123456,
              "Name": "Chromecast Remote",
              "ModelType": "GoogleG9N9N",
              "Mappings": [
                {
                  "Button": "Home",
                  "SingleClick": { "Action": "Copy", "DeliveryMode": "UsbIpKeyboard" },
                  "DoubleClick": { "Action": "TemporaryVoiceShortcut", "Shortcut": "Ctrl+Win", "DeliveryMode": "UsbIpKeyboard" },
                  "LongPress": { "Action": "CustomShortcut", "Shortcut": "   ", "DeliveryMode": "UsbIpKeyboard" }
                }
              ],
              "ApplicationButtonProfiles": [
                {
                  "ExecutablePath": "C:\\Apps\\demo.exe",
                  "Overrides": [
                    {
                      "Button": "Back",
                      "SingleClick": { "Action": "Escape", "DeliveryMode": "UsbIpKeyboard" }
                    }
                  ]
                }
              ]
            }
          ]
        }
        """);

        var normalized = new ConfigService(dirtyPath).Current;
        var dev = Assert.Single(normalized.Devices);
        var home = dev.Mappings.Single(m => m.Button == RemoteButton.Home);
        Assert.Equal(ShortcutDeliveryMode.Standard, home.GetConfiguredAction(ButtonTrigger.SingleClick).DeliveryMode);
        Assert.Equal(ButtonAction.CycleVoiceInputMode, home.GetConfiguredAction(ButtonTrigger.DoubleClick).Action);
        Assert.Null(home.GetConfiguredAction(ButtonTrigger.DoubleClick).Shortcut);
        Assert.Equal(ShortcutDeliveryMode.Standard, home.GetConfiguredAction(ButtonTrigger.DoubleClick).DeliveryMode);
        Assert.Equal(ShortcutDeliveryMode.Standard, home.GetConfiguredAction(ButtonTrigger.LongPress).DeliveryMode);
        Assert.Equal(ShortcutDeliveryMode.Standard,
            dev.ApplicationButtonProfiles.Single(p => p.ExecutablePath.EndsWith("demo.exe", StringComparison.OrdinalIgnoreCase)).Overrides.Single().SingleClick!.DeliveryMode);
    }

    [Fact]
    public void CustomShortcutSequence_PersistsBothStepsOmitsZeroDelayAndNormalizesInvalidFields()
    {
        string path = Path.Combine(_tempDir, "shortcut-sequence.json");
        var service = new ConfigService(path);
        var device = new RemoteDevice
        {
            Id = "g9",
            Name = "Chromecast Remote",
            BluetoothAddress = 0x112233445566,
            ModelType = RemoteModelType.GoogleG9N9N,
            Mappings =
            [
                new ButtonMapping
                {
                    Button = RemoteButton.Right,
                    SingleClick = new ConfiguredButtonAction
                    {
                        Action = ButtonAction.CustomShortcutSequence,
                        Shortcut = "Ctrl+Shift+D",
                        SecondaryShortcut = "RAlt",
                        SecondaryShortcutDelayMs = 50,
                        DeliveryMode = ShortcutDeliveryMode.UsbIpKeyboard
                    },
                    DoubleClick = new ConfiguredButtonAction
                    {
                        Action = ButtonAction.CustomShortcutSequence,
                        Shortcut = "Ctrl+C",
                        SecondaryShortcut = "Ctrl+V",
                        SecondaryShortcutDelayMs = 0
                    }
                }
            ],
            ApplicationButtonProfiles =
            [
                new ApplicationButtonProfile
                {
                    ExecutablePath = @"C:\Apps\editor.exe",
                    Overrides =
                    [
                        new ButtonMapping
                        {
                            Button = RemoteButton.Right,
                            SingleClick = new ConfiguredButtonAction
                            {
                                Action = ButtonAction.CustomShortcutSequence,
                                Shortcut = "Ctrl+Shift+D",
                                SecondaryShortcut = "RAlt",
                                SecondaryShortcutDelayMs = 120
                            }
                        }
                    ]
                }
            ]
        };
        service.Current.Devices.Add(device);
        service.Save();

        var reloaded = new ConfigService(path).Current;
        var mapping = reloaded.Devices.Single().Mappings.Single(m => m.Button == RemoteButton.Right);
        var single = mapping.GetConfiguredAction(ButtonTrigger.SingleClick);
        Assert.Equal(ButtonAction.CustomShortcutSequence, single.Action);
        Assert.Equal("Ctrl+Shift+D", single.Shortcut);
        Assert.Equal("RAlt", single.SecondaryShortcut);
        Assert.Equal(50, single.SecondaryShortcutDelayMs);
        Assert.Equal(ShortcutDeliveryMode.Standard, single.DeliveryMode);

        var dbl = mapping.GetConfiguredAction(ButtonTrigger.DoubleClick);
        Assert.Null(dbl.SecondaryShortcutDelayMs);
        Assert.Equal(0, dbl.EffectiveSecondaryShortcutDelayMs);

        var appOverride = reloaded.Devices.Single().ApplicationButtonProfiles.Single(p => p.ExecutablePath.EndsWith("editor.exe", StringComparison.OrdinalIgnoreCase)).Overrides.Single().SingleClick!;
        Assert.Equal(120, appOverride.SecondaryShortcutDelayMs);

        string dirtyPath = Path.Combine(_tempDir, "shortcut-sequence-dirty.json");
        File.WriteAllText(dirtyPath, """
        {
          "Version": 2,
          "Devices": [
            {
              "Id": "g9",
              "BluetoothAddress": 123456,
              "Name": "Chromecast Remote",
              "ModelType": "GoogleG9N9N",
              "Mappings": [
                {
                  "Button": "Ok",
                  "SingleClick": {
                    "Action": "CustomShortcutSequence",
                    "Shortcut": "Ctrl+Shift+D",
                    "SecondaryShortcut": "  RAlt  ",
                    "SecondaryShortcutDelayMs": 9999,
                    "DeliveryMode": "UsbIpKeyboard"
                  },
                  "DoubleClick": {
                    "Action": "CustomShortcutSequence",
                    "Shortcut": "Ctrl+C",
                    "SecondaryShortcut": "RAlt",
                    "SecondaryShortcutDelayMs": 0
                  },
                  "LongPress": {
                    "Action": "CustomShortcut",
                    "Shortcut": "Ctrl+K",
                    "SecondaryShortcut": "RAlt",
                    "SecondaryShortcutDelayMs": 50
                  }
                }
              ]
            }
          ]
        }
        """);

        var normalized = new ConfigService(dirtyPath).Current;
        var ok = normalized.Devices.Single().Mappings.Single(m => m.Button == RemoteButton.Ok);
        var okSingle = ok.GetConfiguredAction(ButtonTrigger.SingleClick);
        Assert.Equal("RAlt", okSingle.SecondaryShortcut);
        Assert.Equal(ShortcutSequenceDelayPolicy.MaximumDelayMs, okSingle.SecondaryShortcutDelayMs);
        Assert.Equal(ShortcutDeliveryMode.Standard, okSingle.DeliveryMode);

        var okDouble = ok.GetConfiguredAction(ButtonTrigger.DoubleClick);
        Assert.Null(okDouble.SecondaryShortcutDelayMs);

        var okLong = ok.GetConfiguredAction(ButtonTrigger.LongPress);
        Assert.Null(okLong.SecondaryShortcut);
        Assert.Null(okLong.SecondaryShortcutDelayMs);
    }

    [Fact]
    public void Load_IgnoresRemovedCustomApplicationFocusFields()
    {
        string path = Path.Combine(_tempDir, "legacy-custom-app-focus.json");
        File.WriteAllText(path, """
        {
          "Version": 1,
          "CustomApplications": [
            {
              "Id": "app-1",
              "DisplayName": "Doubao",
              "ExecutablePath": "C:\\Apps\\Doubao\\Doubao.exe",
              "FocusStrategy": 1,
              "FocusShortcut": "Ctrl+L"
            }
          ]
        }
        """);

        var service = new ConfigService(path);
        var profile = Assert.Single(service.Current.CustomApplications);
        Assert.Equal("app-1", profile.Id);
        Assert.Equal("Doubao", profile.DisplayName);
        Assert.Equal(@"C:\Apps\Doubao\Doubao.exe", profile.ExecutablePath);

        service.Save();
        string savedJson = File.ReadAllText(path);
        Assert.DoesNotContain("FocusStrategy", savedJson);
        Assert.DoesNotContain("FocusShortcut", savedJson);
    }

    [Fact]
    public void Load_SkipsObsoleteOrUnknownPreferredButtonChannelSourcesWithoutCorruptingConfig()
    {
        // "Etw" is a removed capture source; numeric 4 is an obsolete enum slot. Both must be skipped.
        string path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, """
        {
          "Version": 2,
          "HasCompletedOnboarding": true,
          "SelectedDeviceId": "DEV_G9",
          "Devices": [
            {
              "Id": "DEV_G9",
              "BluetoothAddress": 78427466788812,
              "Name": "Chromecast Remote",
              "ModelType": "GoogleG9N9N",
              "Mappings": [
                {
                  "Button": "Home",
                  "SingleClick": { "Action": "TaskView" }
                }
              ],
              "PreferredButtonChannels": {
                "Home": { "Source": "Etw", "Model": "GoogleG9N9N" },
                "Back": { "Source": 4, "Model": "GoogleG9N9N" },
                "Mute": { "Source": "RawInput", "Model": "GoogleG9N9N", "Firmware": "26.5" },
                "UnknownButton": { "Source": "RawInput", "Model": "GoogleG9N9N" }
              }
            }
          ]
        }
        """);

        var service = new ConfigService(path);

        Assert.True(service.Current.HasCompletedOnboarding);
        Assert.Equal("DEV_G9", service.Current.SelectedDeviceId);
        Assert.Empty(Directory.GetFiles(_tempDir, "config.json.corrupt.*"));

        var device = Assert.Single(service.Current.Devices);
        Assert.Equal(ButtonAction.TaskView,
            device.Mappings.Single(m => m.Button == RemoteButton.Home).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Single(device.PreferredButtonChannels);
        Assert.Equal(OrdinaryButtonCaptureSource.RawInput, device.PreferredButtonChannels[RemoteButton.Mute].Source);
        Assert.Equal("26.5", device.PreferredButtonChannels[RemoteButton.Mute].Firmware);
        Assert.False(device.PreferredButtonChannels.ContainsKey(RemoteButton.Home));
        Assert.False(device.PreferredButtonChannels.ContainsKey(RemoteButton.Back));
    }

    [Fact]
    public void Load_UpgradesLegacyV1Backup_PreservingV1BackupFile()
    {
        string path = Path.Combine(_tempDir, "corrupt-main-config.json");
        string bakPath = path + ".bak";
        File.WriteAllText(path, "{ broken json");
        File.WriteAllText(bakPath, """
        {
          "Version": 1,
          "SelectedDeviceId": "DEV_BAK",
          "Devices": [
            {
              "Id": "DEV_BAK",
              "BluetoothAddress": 123456,
              "Name": "Backup Remote",
              "ModelType": "GoogleG9N9N",
              "Mappings": [
                {
                  "Button": "Power",
                  "ClickAction": "KeyboardShortcut",
                  "ClickShortcut": "Ctrl+Alt+B"
                }
              ]
            }
          ]
        }
        """);

        var service = new ConfigService(path);
        Assert.Equal(2, service.Current.Version);
        Assert.Single(service.Current.Devices);

        string legacyBackupPath = path + ".v1.bak";
        Assert.True(File.Exists(legacyBackupPath));
        Assert.Contains("Ctrl+Alt+B", File.ReadAllText(legacyBackupPath));
    }

    [Fact]
    public void FutureVersionConfig_IsLoadedReadOnlyAndNeverOverwritesMainOrBackup()
    {
        string path = Path.Combine(_tempDir, "future-config.json");
        string backupPath = path + ".bak";
        const string futureJson = """
        {
          "Version": 3,
          "Language": "zh-CN",
          "FutureOnlyField": "must-survive",
          "Devices": []
        }
        """;
        File.WriteAllText(path, futureJson);
        File.WriteAllText(backupPath, futureJson);

        var service = new ConfigService(path);
        Assert.True(service.IsReadOnlyDueToFutureVersion);
        Assert.True(service.HasSaveFailure);
        Assert.Equal(3, service.Current.Version);

        service.Update(cfg => cfg.Language = "en-US");
        Assert.False(service.Save());
        Assert.False(service.TrySaveOnboarding(new InputToolConfig(), new RemoteDevice(), true, out _));
        Assert.Equal(3, service.Current.Version);

        Assert.Equal(futureJson, File.ReadAllText(path));
        Assert.Equal(futureJson, File.ReadAllText(backupPath));

        var reloaded = new ConfigService(path);
        Assert.True(reloaded.IsReadOnlyDueToFutureVersion);
        Assert.Equal(futureJson, File.ReadAllText(path));
    }

    [Fact]
    public void FutureVersionBackup_IsPreservedWhenMainFileIsCorrupt()
    {
        string path = Path.Combine(_tempDir, "future-backup-config.json");
        string backupPath = path + ".bak";
        const string futureJson = """
        {
          "Version": 4,
          "FutureOnlyField": "backup-must-survive"
        }
        """;
        File.WriteAllText(path, "{ corrupt");
        File.WriteAllText(backupPath, futureJson);

        var service = new ConfigService(path);
        Assert.True(service.IsReadOnlyDueToFutureVersion);
        Assert.Equal(4, service.Current.Version);
        Assert.Equal(futureJson, File.ReadAllText(backupPath));
        Assert.False(service.Save());
    }

    [Fact]
    public void FutureVersionWithUnknownEnumValues_IsDetectedBeforeDeserialization()
    {
        string path = Path.Combine(_tempDir, "future-enum-config.json");
        string backupPath = path + ".bak";
        const string futureJson = """
        {
          "Version": 3,
          "ColorMode": "FutureThemeMode",
          "InputTool": { "Tool": "FutureVoiceTool" },
          "Devices": [
            {
              "Id": "DEV_FUTURE",
              "ModelType": "FutureRemoteModel",
              "Mappings": [
                {
                  "Button": "FutureButton",
                  "SingleClick": { "Action": "FutureAction" }
                }
              ]
            }
          ],
          "FutureOnlyField": "must-survive"
        }
        """;
        File.WriteAllText(path, futureJson);
        File.WriteAllText(backupPath, futureJson);

        var service = new ConfigService(path);

        Assert.True(service.IsReadOnlyDueToFutureVersion);
        Assert.True(service.HasSaveFailure);
        Assert.Equal(3, service.Current.Version);
        Assert.Equal(futureJson, File.ReadAllText(path));
        Assert.Equal(futureJson, File.ReadAllText(backupPath));
        Assert.Empty(Directory.GetFiles(_tempDir, "future-enum-config.json.corrupt.*"));
        Assert.Empty(Directory.GetFiles(_tempDir, "future-enum-config.json.bak.corrupt.*"));

        service.Update(cfg => cfg.Language = "en-US");
        Assert.False(service.Save());
        Assert.Equal(futureJson, File.ReadAllText(path));
        Assert.Equal(futureJson, File.ReadAllText(backupPath));
    }

    [Fact]
    public void FutureVersionBackupWithUnknownEnumValues_IsPreservedWhenMainFileIsCorrupt()
    {
        string path = Path.Combine(_tempDir, "future-enum-backup-config.json");
        string backupPath = path + ".bak";
        const string futureJson = """
        {
          "Version": 4,
          "ColorMode": "FutureThemeMode",
          "FutureOnlyField": "backup-must-survive"
        }
        """;
        File.WriteAllText(path, "{ corrupt");
        File.WriteAllText(backupPath, futureJson);

        var service = new ConfigService(path);

        Assert.True(service.IsReadOnlyDueToFutureVersion);
        Assert.Equal(4, service.Current.Version);
        Assert.Equal(futureJson, File.ReadAllText(backupPath));
        Assert.False(service.Save());
        Assert.Equal(futureJson, File.ReadAllText(backupPath));
    }

    [Theory]
    [InlineData("{\"Version\":2,\"version\":3,\"ColorMode\":\"FutureThemeMode\"}")]
    [InlineData("{\"version\":3,\"Version\":2,\"ColorMode\":\"FutureThemeMode\"}")]
    [InlineData("{\"Version\":3,\"version\":2,\"ColorMode\":\"FutureThemeMode\"}")]
    [InlineData("{\"Version\":2,\"Version\":3,\"ColorMode\":\"FutureThemeMode\"}")]
    [InlineData("{\"Version\":3.0,\"ColorMode\":\"FutureThemeMode\"}")]
    public void DuplicateOrNonIntegerVersionKeys_WithFutureVersion_AreTreatedAsFutureVersion(string futureJson)
    {
        string path = Path.Combine(_tempDir, $"dup-version-{Guid.NewGuid():N}.json");
        string backupPath = path + ".bak";
        const string backupJson = """{"Version":2,"Language":"zh-CN"}""";
        File.WriteAllText(path, futureJson);
        File.WriteAllText(backupPath, backupJson);

        var service = new ConfigService(path);

        Assert.True(service.IsReadOnlyDueToFutureVersion);
        Assert.True(service.HasSaveFailure);
        Assert.Equal(3, service.Current.Version);
        Assert.Equal(futureJson, File.ReadAllText(path));
        Assert.Equal(backupJson, File.ReadAllText(backupPath));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.corrupt.*"));

        Assert.False(service.Save());
        Assert.Equal(futureJson, File.ReadAllText(path));
        Assert.Equal(backupJson, File.ReadAllText(backupPath));
    }

    [Fact]
    public void LockedConfigFile_IsNotQuarantinedOrOverwrittenAndRecoversOnReload()
    {
        string path = Path.Combine(_tempDir, "locked-config.json");
        var initial = new ConfigService(path);
        initial.Update(cfg =>
        {
            cfg.HasCompletedOnboarding = true;
            cfg.SelectedDeviceId = "KEEP_ME";
            cfg.VoiceAutoStopMinutes = 15;
        });

        ConfigService blocked;
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            blocked = new ConfigService(path);
            Assert.True(blocked.IsReadBlocked);
            Assert.True(blocked.HasSaveFailure);
            Assert.Empty(Directory.GetFiles(_tempDir, "locked-config.json.corrupt.*"));

            blocked.Update(cfg => cfg.VoiceAutoStopMinutes = 30);
            Assert.False(blocked.Save());
        }

        // Once the lock is released, Load() recovers the preserved original file and clears ReadBlocked.
        blocked.Load();
        Assert.False(blocked.IsReadBlocked);
        Assert.False(blocked.HasSaveFailure);
        Assert.True(blocked.Current.HasCompletedOnboarding);
        Assert.Equal("KEEP_ME", blocked.Current.SelectedDeviceId);
        Assert.Equal(15, blocked.Current.VoiceAutoStopMinutes);
        Assert.Empty(Directory.GetFiles(_tempDir, "locked-config.json.corrupt.*"));
    }

    [Fact]
    public void LockedBackupFile_ClearsReadBlockedAndRestoresMainConfigOnReload()
    {
        string path = Path.Combine(_tempDir, "locked-backup-config.json");
        string backupPath = path + ".bak";

        var initial = new ConfigService(path);
        initial.Current.HasCompletedOnboarding = true;
        initial.Current.SelectedDeviceId = "BAK_DEV";
        initial.Current.Devices.Add(new RemoteDevice
        {
            Id = "BAK_DEV",
            Name = "Backup Remote",
            BluetoothAddress = 0x112233445566,
            ModelType = RemoteModelType.GoogleG9N9N
        });
        Assert.True(initial.Save());
        // Second save ensures .bak contains the saved config.
        Assert.True(initial.Save());
        Assert.True(File.Exists(backupPath));

        File.Delete(path);
        Assert.False(File.Exists(path));

        ConfigService blocked;
        using (new FileStream(backupPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            blocked = new ConfigService(path);
            Assert.True(blocked.IsReadBlocked);
            Assert.True(blocked.HasSaveFailure);
            Assert.False(blocked.Save());
        }

        blocked.Load();
        Assert.False(blocked.IsReadBlocked);
        Assert.False(blocked.HasSaveFailure);
        Assert.True(blocked.Current.HasCompletedOnboarding);
        Assert.Equal("BAK_DEV", blocked.Current.SelectedDeviceId);
        Assert.Single(blocked.Current.Devices);
        Assert.True(File.Exists(path));
        Assert.True(blocked.Save());
    }

    [Fact]
    public void ReadBlockedAfterPriorSaveFailure_RaisesSaveFailureChanged()
    {
        string path = Path.Combine(_tempDir, "save-then-read-blocked.json");
        var service = new ConfigService(path);
        service.Update(cfg => cfg.VoiceAutoStopMinutes = 15);
        Assert.False(service.HasSaveFailure);
        Assert.False(service.IsReadBlocked);

        int notifications = 0;
        service.SaveFailureChanged += () => notifications++;

        // Trigger a write failure first while config.json is locked (HasSaveFailure becomes true, IsReadBlocked stays false).
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.False(service.Save());
            Assert.True(service.HasSaveFailure);
            Assert.False(service.IsReadBlocked);
            Assert.Equal(1, notifications);

            // Now Load() encounters the lock and transitions IsReadBlocked false -> true;
            // SaveFailureChanged must still fire so UI banners switch to read-blocked.
            service.Load();
            Assert.True(service.HasSaveFailure);
            Assert.True(service.IsReadBlocked);
            Assert.Equal(2, notifications);
        }
    }

    [Fact]
    public void Load_ToleratesRemovedOnnModelAndButtonsWithoutQuarantiningConfig()
    {
        string path = Path.Combine(_tempDir, "legacy-onn-config.json");
        File.WriteAllText(path, """
        {
          "Version": 2,
          "HasCompletedOnboarding": true,
          "SelectedDeviceId": "DEV_G9",
          "Devices": [
            {
              "Id": "DEV_G9",
              "BluetoothAddress": 78427466788812,
              "Name": "Chromecast Remote",
              "ModelType": "GoogleG9N9N",
              "Mappings": [
                {
                  "Button": "Home",
                  "SingleClick": { "Action": "TaskView" }
                }
              ]
            },
            {
              "Id": "DEV_ONN",
              "BluetoothAddress": 18838586676582,
              "Name": "TV BLE Remote",
              "ModelType": "OnnVoiceRemote",
              "Mappings": [
                {
                  "Button": "Home",
                  "SingleClick": { "Action": "TaskView" }
                },
                {
                  "Button": "DisneyPlus",
                  "SingleClick": { "Action": "PlayPause" }
                },
                {
                  "Button": "HboMax",
                  "SingleClick": { "Action": "VolumeMute" }
                }
              ],
              "ApplicationButtonProfiles": [
                {
                  "ExecutablePath": "C:\\Apps\\demo.exe",
                  "Overrides": [
                    {
                      "Button": "DisneyPlus",
                      "SingleClick": { "Action": "Copy" }
                    },
                    {
                      "Button": "Back",
                      "SingleClick": { "Action": "Escape" }
                    }
                  ]
                }
              ],
              "PreferredButtonChannels": {
                "DisneyPlus": { "Source": "RawInput", "Model": "OnnVoiceRemote" }
              },
              "WheelOverrides": {
                "HboMax": { "Action": "Copy" }
              }
            }
          ]
        }
        """);

        var service = new ConfigService(path);

        Assert.True(service.Current.HasCompletedOnboarding);
        Assert.Equal("DEV_G9", service.Current.SelectedDeviceId);
        Assert.Empty(Directory.GetFiles(_tempDir, "legacy-onn-config.json.corrupt.*"));
        Assert.Equal(2, service.Current.Devices.Count);

        var g9 = service.Current.Devices.Single(d => d.Id == "DEV_G9");
        Assert.Equal(RemoteModelType.GoogleG9N9N, g9.ModelType);

        var legacyOnn = service.Current.Devices.Single(d => d.Id == "DEV_ONN");
        Assert.Equal(RemoteModelType.Unknown, legacyOnn.ModelType);
        Assert.Single(legacyOnn.Mappings);
        Assert.Equal(RemoteButton.Home, legacyOnn.Mappings[0].Button);
        Assert.DoesNotContain(legacyOnn.Mappings, m => m.Button == RemoteButton.None);

        var demoProfile = legacyOnn.ApplicationButtonProfiles.Single(
            p => p.ExecutablePath.EndsWith("demo.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(RemoteButton.Back, Assert.Single(demoProfile.Overrides).Button);
        Assert.Empty(legacyOnn.PreferredButtonChannels);
        Assert.Null(legacyOnn.WheelOverrides);

        Assert.True(service.Save());
        string savedJson = File.ReadAllText(path);
        Assert.DoesNotContain("OnnVoiceRemote", savedJson);
        Assert.DoesNotContain("DisneyPlus", savedJson);
        Assert.DoesNotContain("HboMax", savedJson);
    }
}
