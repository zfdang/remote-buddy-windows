// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Text;
using System.Text.Json;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public sealed class ShortcutWheelTests : IDisposable
{
    private readonly string _tempDir;

    public ShortcutWheelTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "rb-wheel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void Buttons_EveryModelHasNineDistinctSlotsWithBackupKeys()
    {
        foreach (RemoteModelType model in Enum.GetValues<RemoteModelType>())
        {
            var ring = ShortcutWheel.RingButtons(model);
            Assert.Equal(8, ring.Count);
            Assert.DoesNotContain(RemoteButton.Ok, ring);

            var buttons = ShortcutWheel.Buttons(model);
            Assert.Equal(9, buttons.Count);
            Assert.Equal(9, buttons.Distinct().Count());
            Assert.Equal(RemoteButton.Ok, buttons[^1]);

            var defaults = ShortcutWheel.Defaults(model);
            Assert.Equal(9, defaults.Count);
            foreach (var button in buttons)
            {
                Assert.True(defaults.ContainsKey(button), $"{model}: missing default for {button}");
                Assert.True(ShortcutWheel.Allows(defaults[button].Action), $"{model}: default action not allowed");
                string? key = BackupButtonKeys.ToV1Key(button);
                Assert.False(string.IsNullOrEmpty(key), $"{model}: no backup key for {button}");
                Assert.True(BackupButtonKeys.TryFromV1Key(key!, out var roundTrip));
                Assert.Equal(button, roundTrip);
            }
        }
    }

    [Fact]
    public void Defaults_AreUnifiedAndPositionedFromTwelveOClockWithCenterOk()
    {
        var ring = ShortcutWheel.RingButtons(RemoteModelType.XiaomiRC001);
        Assert.Equal(
            new[]
            {
                RemoteButton.Up, RemoteButton.VolumeUp, RemoteButton.Right, RemoteButton.VolumeDown,
                RemoteButton.Down, RemoteButton.Menu, RemoteButton.Left, RemoteButton.Home
            },
            ring);

        foreach (RemoteModelType model in Enum.GetValues<RemoteModelType>())
        {
            var modelRing = ShortcutWheel.RingButtons(model);
            var defaults = ShortcutWheel.Defaults(model);
            Assert.Equal(ButtonAction.VolumeUp, defaults[modelRing[0]].Action);
            Assert.Equal(ButtonAction.AppSwitcher, defaults[modelRing[1]].Action);
            Assert.Equal(ButtonAction.Paste, defaults[modelRing[2]].Action);
            Assert.Equal(ButtonAction.QuitApp, defaults[modelRing[3]].Action);
            Assert.Equal(ButtonAction.VolumeDown, defaults[modelRing[4]].Action);
            Assert.Equal(ButtonAction.OpenCommonPhrases, defaults[modelRing[5]].Action);
            Assert.Equal(ButtonAction.Copy, defaults[modelRing[6]].Action);
            Assert.Equal(ButtonAction.OpenExplorer, defaults[modelRing[7]].Action);
            Assert.Equal(ButtonAction.OpenUrl, defaults[RemoteButton.Ok].Action);
            Assert.Equal(ShortcutWheel.DefaultCenterUrl, defaults[RemoteButton.Ok].Url);
        }
    }

    [Theory]
    [InlineData((ButtonAction)9999, false)]
    [InlineData(ButtonAction.ToggleVoice, false)]
    [InlineData(ButtonAction.OpenShortcutWheel, false)]
    [InlineData(ButtonAction.DirectPassthrough, false)]
    [InlineData(ButtonAction.RepeatSingleClick, false)]
    [InlineData(ButtonAction.Disabled, true)]
    [InlineData(ButtonAction.Copy, true)]
    [InlineData(ButtonAction.OpenCommonPhrases, true)]
    [InlineData(ButtonAction.TextSnippet, true)]
    public void Allows_OnlySupportedWheelActions(ButtonAction action, bool expected) =>
        Assert.Equal(expected, ShortcutWheel.Allows(action));

    [Fact]
    public void Device_SetWheelAction_StoresOnlyNonDefaultOverrides()
    {
        var device = CreateDevice("dev-wheel", RemoteModelType.XiaomiRC001);
        Assert.Null(device.WheelOverrides);
        Assert.Equal(ButtonAction.VolumeUp, device.GetWheelAction(RemoteButton.Up).Action);
        Assert.Equal(ButtonAction.OpenUrl, device.GetWheelAction(RemoteButton.Ok).Action);
        Assert.Equal(ShortcutWheel.DefaultCenterUrl, device.GetWheelAction(RemoteButton.Ok).Url);

        Assert.True(device.SetWheelAction(RemoteButton.Up, new ConfiguredButtonAction { Action = ButtonAction.Copy }));
        Assert.NotNull(device.WheelOverrides);
        Assert.Single(device.WheelOverrides!);
        Assert.Equal(ButtonAction.Copy, device.GetWheelAction(RemoteButton.Up).Action);
        Assert.Equal(ButtonAction.Copy, device.WheelActions[RemoteButton.Up].Action);

        // Setting the default value removes the override instead of persisting redundant state.
        Assert.True(device.SetWheelAction(RemoteButton.Up, new ConfiguredButtonAction { Action = ButtonAction.VolumeUp }));
        Assert.Null(device.WheelOverrides);

        // Center OK is editable and removes its override when restored to default URL.
        Assert.True(device.SetWheelAction(RemoteButton.Ok, new ConfiguredButtonAction { Action = ButtonAction.Paste }));
        Assert.Single(device.WheelOverrides!);
        Assert.Equal(ButtonAction.Paste, device.GetWheelAction(RemoteButton.Ok).Action);
        Assert.True(device.SetWheelAction(RemoteButton.Ok, new ConfiguredButtonAction { Action = ButtonAction.OpenUrl, Url = ShortcutWheel.DefaultCenterUrl }));
        Assert.Null(device.WheelOverrides);

        // Disallowed actions and buttons outside the wheel are rejected.
        Assert.False(device.SetWheelAction(RemoteButton.Up, new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough }));
        Assert.False(device.SetWheelAction(RemoteButton.Up, new ConfiguredButtonAction { Action = ButtonAction.OpenShortcutWheel }));
        Assert.False(device.SetWheelAction(RemoteButton.Up, new ConfiguredButtonAction { Action = ButtonAction.RepeatSingleClick }));
        Assert.False(device.SetWheelAction(RemoteButton.Back, new ConfiguredButtonAction { Action = ButtonAction.Copy }));
        Assert.Null(device.WheelOverrides);
    }

    [Fact]
    public void Device_NormalizeWheelOverrides_DropsUnknownInvalidAndDefaultEntries()
    {
        var device = CreateDevice("dev-norm", RemoteModelType.XiaomiRC001);
        device.WheelOverrides = new Dictionary<string, ConfiguredButtonAction>
        {
            ["Up"] = new() { Action = ButtonAction.Copy },
            ["Right"] = new() { Action = ButtonAction.Paste }, // equals default → dropped
            ["Left"] = new() { Action = ButtonAction.DirectPassthrough }, // not allowed → dropped
            ["Down"] = new() { Action = (ButtonAction)9999 },
            ["Menu"] = new() { Action = ButtonAction.ToggleVoice },
            ["Back"] = new() { Action = ButtonAction.SystemPower }, // not a wheel slot → dropped
            ["Ok"] = new() { Action = ButtonAction.OpenUrl, Url = ShortcutWheel.DefaultCenterUrl }, // equals default → dropped
            ["Bogus"] = new() { Action = ButtonAction.Copy } // unparsable → dropped
        };

        device.NormalizeWheelOverrides();

        Assert.NotNull(device.WheelOverrides);
        Assert.Single(device.WheelOverrides!);
        Assert.Equal(ButtonAction.Copy, device.WheelOverrides!["Up"].Action);
    }

    [Fact]
    public void ConfigService_NormalizesWheelOverridesOnLoadAndRoundTrips()
    {
        string path = Path.Combine(_tempDir, "wheel-config.json");
        var config = new ConfigService(path);
        var device = CreateDevice("dev-cfg", RemoteModelType.G10SProBT);
        device.WheelOverrides = new Dictionary<string, ConfiguredButtonAction>
        {
            ["Down"] = new() { Action = ButtonAction.CustomShortcut, Shortcut = "CMD+C" },
            ["Up"] = new() { Action = ButtonAction.RepeatSingleClick },
            ["Bogus"] = new() { Action = ButtonAction.Copy }
        };
        config.Update(cfg => cfg.Devices.Add(device), save: true);

        // The LoadFromFile normalization runs on the same configuration on first read.
        var reloaded = new ConfigService(path).Current;
        var saved = Assert.Single(reloaded.Devices);
        Assert.NotNull(saved.WheelOverrides);
        Assert.Single(saved.WheelOverrides!);
        Assert.Equal(ButtonAction.CustomShortcut, saved.GetWheelAction(RemoteButton.Down).Action);
        Assert.Equal("CMD+C", saved.GetWheelAction(RemoteButton.Down).Shortcut);
        Assert.Equal(ButtonAction.OpenExplorer, saved.GetWheelAction(RemoteButton.PageUp).Action); // default untouched
    }

    [Fact]
    public void ConfigService_CloneConfig_PreservesWheelOverrides()
    {
        string path = Path.Combine(_tempDir, "wheel-clone.json");
        var config = new ConfigService(path);
        var device = CreateDevice("dev-clone", RemoteModelType.XiaomiRC001);
        device.WheelOverrides = new Dictionary<string, ConfiguredButtonAction>
        {
            ["VolumeUp"] = new() { Action = ButtonAction.Paste }
        };
        config.Update(cfg => cfg.Devices.Add(device), save: true);

        var cloned = new ConfigService(path).Current.Devices.Single();
        Assert.Equal(ButtonAction.Paste, cloned.GetWheelAction(RemoteButton.VolumeUp).Action);
    }

    [Fact]
    public void AppConfig_CustomApplicationReferenceCountsAndCleanupCoverWheelOverrides()
    {
        var config = new AppConfig();
        var app = new CustomApplicationProfile
        {
            Id = "app-wheel",
            DisplayName = "Notes",
            ExecutablePath = @"C:\Apps\Notes.exe"
        };
        config.CustomApplications.Add(app);
        var device = CreateDevice("dev-ref", RemoteModelType.XiaomiRC001);
        device.SetWheelAction(RemoteButton.Left, new ConfiguredButtonAction
        {
            Action = ButtonAction.OpenCustomApplication,
            ApplicationProfileId = app.Id,
            Arguments = "--new"
        });
        config.Devices.Add(device);

        Assert.Equal(1, config.CountCustomApplicationReferences(app.Id));
        Assert.True(config.RemoveCustomApplicationProfile(app.Id));

        var cleaned = device.GetWheelAction(RemoteButton.Left);
        Assert.Equal(ButtonAction.OpenCustomApplication, cleaned.Action);
        Assert.Null(cleaned.ApplicationProfileId);
        Assert.Null(cleaned.Arguments);
        Assert.Equal(0, config.CountCustomApplicationReferences(app.Id));
    }

    [Fact]
    public void MappingBackupV2_ExportAndImportRoundTripsWheelOverrides()
    {
        var source = CreateDevice("dev-src", RemoteModelType.XiaomiRC001);
        Assert.True(source.SetWheelAction(RemoteButton.Up, new ConfiguredButtonAction
        {
            Action = ButtonAction.CustomShortcut,
            Shortcut = "Ctrl+Shift+V"
        }));

        var exported = MappingBackupCodec.Export(source, []);
        Assert.Empty(exported.OmittedBindings);

        string json = Encoding.UTF8.GetString(exported.Data);
        Assert.Contains("\"version\": 2", json);
        using (var doc = JsonDocument.Parse(json))
        {
            var global = doc.RootElement.GetProperty("scopes").EnumerateArray()
                .Single(scope => scope.GetProperty("scope").GetString() == "*");
            var wheel = global.GetProperty("wheel");
            Assert.Equal(9, wheel.GetArrayLength());
            var up = wheel.EnumerateArray().Single(e => e.GetProperty("button").GetString() == "up");
            Assert.Equal("singleClick", up.GetProperty("trigger").GetString());
            Assert.Equal(nameof(ButtonAction.CustomShortcut), up.GetProperty("action").GetString());
            var ok = wheel.EnumerateArray().Single(e => e.GetProperty("button").GetString() == "ok");
            Assert.Equal("singleClick", ok.GetProperty("trigger").GetString());
            Assert.Equal(nameof(ButtonAction.OpenUrl), ok.GetProperty("action").GetString());
            Assert.Equal(ShortcutWheel.DefaultCenterUrl, ok.GetProperty("url").GetString());
        }

        var envelope = SettingsBackupCodec.Decode(exported.Data, BackupKind.Mappings, RemoteModelType.XiaomiRC001);
        var target = CreateDevice("dev-dst", RemoteModelType.XiaomiRC001);
        var plan = MappingBackupCodec.PlanImport(target, [], envelope, []);
        Assert.NotNull(plan.WheelOverrides);
        Assert.Single(plan.WheelOverrides!);
        Assert.Contains(plan.DiffItems, item => item.ButtonLabel.Contains("快捷轮盘") || item.ButtonLabel.Contains("Shortcut Wheel"));

        string targetPath = Path.Combine(_tempDir, "wheel-backup-target.json");
        var targetConfig = new ConfigService(targetPath);
        targetConfig.Update(cfg => cfg.Devices.Add(target), save: true);
        MappingBackupCodec.ApplyImport(targetConfig, target, plan);

        var saved = new ConfigService(targetPath).Current.Devices.Single();
        var restored = saved.GetWheelAction(RemoteButton.Up);
        Assert.Equal(ButtonAction.CustomShortcut, restored.Action);
        Assert.Equal("Ctrl+Shift+V", restored.Shortcut);
        Assert.Equal(ButtonAction.AppSwitcher, saved.GetWheelAction(RemoteButton.VolumeUp).Action);
        Assert.Equal(ShortcutWheel.DefaultCenterUrl, saved.GetWheelAction(RemoteButton.Ok).Url);
    }

    [Fact]
    public void MappingBackupV2_ImportResetsWheelToDefaultsWhenIncomingMatchesDefaults()
    {
        var source = CreateDevice("dev-default", RemoteModelType.XiaomiRC001);
        var exported = MappingBackupCodec.Export(source, []);

        var target = CreateDevice("dev-overridden", RemoteModelType.XiaomiRC001);
        Assert.True(target.SetWheelAction(RemoteButton.Right, new ConfiguredButtonAction { Action = ButtonAction.Copy }));
        var envelope = SettingsBackupCodec.Decode(exported.Data, BackupKind.Mappings, RemoteModelType.XiaomiRC001);
        var plan = MappingBackupCodec.PlanImport(target, [], envelope, []);
        Assert.Null(plan.WheelOverrides);
        Assert.NotEmpty(plan.DiffItems);

        string path = Path.Combine(_tempDir, "wheel-reset.json");
        var config = new ConfigService(path);
        config.Update(cfg => cfg.Devices.Add(target), save: true);
        MappingBackupCodec.ApplyImport(config, target, plan);

        Assert.Null(new ConfigService(path).Current.Devices.Single().WheelOverrides);
    }

    [Fact]
    public void MappingBackupV2_SelectiveAppScopeImportDoesNotTouchWheel()
    {
        var source = CreateDevice("dev-sel-src", RemoteModelType.XiaomiRC001);
        Assert.True(source.SetWheelAction(RemoteButton.Up, new ConfiguredButtonAction { Action = ButtonAction.Copy }));
        source.ApplicationButtonProfiles.Add(new ApplicationButtonProfile
        {
            ExecutablePath = @"C:\Apps\Code.exe",
            Overrides =
            [
                new ButtonMapping
                {
                    Button = RemoteButton.Back,
                    SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Paste }
                }
            ]
        });

        var exportScopes = MappingBackupCodec.InspectExportScopes(source, []);
        var codeScope = exportScopes.Single(scope => !scope.IsGlobal);
        var appOnly = MappingBackupCodec.Export(source, [], new HashSet<string> { codeScope.ScopeId });

        var target = CreateDevice("dev-sel-dst", RemoteModelType.XiaomiRC001);
        var targetConfig = new ConfigService(Path.Combine(_tempDir, "wheel-sel.json"));
        targetConfig.Update(cfg => cfg.Devices.Add(target), save: true);
        var envelope = SettingsBackupCodec.Decode(appOnly.Data, BackupKind.Mappings, RemoteModelType.XiaomiRC001);
        var plan = MappingBackupCodec.PlanImport(
            target, [], envelope, [new InstalledAppDescriptor("Code", @"D:\Tools\Code.exe")]);
        Assert.False(plan.ReplaceGlobal);
        MappingBackupCodec.ApplyImport(targetConfig, target, plan);

        Assert.Null(target.WheelOverrides);
        Assert.Equal(ButtonAction.VolumeUp, target.GetWheelAction(RemoteButton.Up).Action);
    }

    [Fact]
    public void MappingBackupV2_G9N9NKeepsWheelCenterSeparateFromGlobalAndBrowserOk()
    {
        var source = CreateDevice("g9-src", RemoteModelType.GoogleG9N9N);
        var customCenter = new ConfiguredButtonAction { Action = ButtonAction.CustomShortcut, Shortcut = "Ctrl+V" };
        Assert.True(source.SetWheelAction(RemoteButton.Ok, customCenter));
        source.SeedDefaultApplicationProfiles();
        var chromeProfile = source.ApplicationButtonProfiles.Single(p => p.Preset == PresetApplication.Chrome);
        chromeProfile.Overrides.Add(new ButtonMapping
        {
            Button = RemoteButton.Ok,
            SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Space }
        });

        var exported = MappingBackupCodec.Export(source, []);
        var decoded = SettingsBackupCodec.Decode(exported.Data, BackupKind.Mappings, RemoteModelType.GoogleG9N9N);
        var scopes = MappingBackupCodec.InspectImportScopes(source, decoded);
        var globalId = MappingScopeBackup.GlobalScopeId;
        var chromeId = scopes.Single(s => !s.IsGlobal && s.DisplayName.Contains("chrome", StringComparison.OrdinalIgnoreCase)).ScopeId;

        var target = CreateDevice("g9-dst", RemoteModelType.GoogleG9N9N);
        target.Mappings.Single(m => m.Button == RemoteButton.Ok).SingleClick = ConfiguredButtonAction.Disabled;
        string path = Path.Combine(_tempDir, "g9-wheel-sep.json");
        var config = new ConfigService(path);
        config.Update(cfg => cfg.Devices.Add(target), save: true);

        var appPlan = MappingBackupCodec.PlanImport(target, [], decoded,
            [new InstalledAppDescriptor("Google Chrome", @"C:\Program Files\Google\Chrome\Application\chrome.exe")],
            new HashSet<string> { chromeId });
        MappingBackupCodec.ApplyImport(config, target, appPlan);
        Assert.Equal(ShortcutWheel.DefaultCenterUrl, target.GetWheelAction(RemoteButton.Ok).Url);
        Assert.Equal(ButtonAction.Disabled, target.Mappings.Single(m => m.Button == RemoteButton.Ok).SingleClick!.Action);

        var globalPlan = MappingBackupCodec.PlanImport(target, [], decoded, [], new HashSet<string> { globalId });
        MappingBackupCodec.ApplyImport(config, target, globalPlan);

        var reloaded = new ConfigService(path).Current.Devices.Single();
        Assert.Equal(ButtonAction.OpenShortcutWheel, reloaded.Mappings.Single(m => m.Button == RemoteButton.Ok).SingleClick!.Action);
        Assert.Equal(customCenter, reloaded.GetWheelAction(RemoteButton.Ok));
        var resolvedChromeOk = reloaded.ResolveButtonMapping(RemoteButton.Ok, @"C:\Program Files\Google\Chrome\Application\chrome.exe")!;
        Assert.Equal(ButtonAction.Space, resolvedChromeOk.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
    }

    [Fact]
    public void MappingBackupV2_RejectsInvalidWheelPayloads()
    {
        var source = CreateDevice("dev-invalid", RemoteModelType.XiaomiRC001);
        byte[] exportedBytes = MappingBackupCodec.Export(source, []).Data;

        static byte[] Mutate(byte[] bytes, Action<SettingsBackupEnvelope> mutate)
        {
            var envelope = SettingsBackupCodec.Decode(bytes, BackupKind.Mappings, RemoteModelType.XiaomiRC001);
            mutate(envelope);
            return JsonSerializer.SerializeToUtf8Bytes(envelope);
        }

        void AssertRejected(byte[] bytes)
        {
            var target = CreateDevice("dev-target", RemoteModelType.XiaomiRC001);
            var ex = Assert.Throws<BackupErrorException>(() =>
                MappingBackupCodec.PlanImport(
                    target,
                    [],
                    SettingsBackupCodec.Decode(bytes, BackupKind.Mappings, target.ModelType),
                    []));
            Assert.Equal(BackupErrorCode.InvalidContent, ex.Code);
        }

        // Missing wheel section on the global scope.
        AssertRejected(Mutate(exportedBytes, env => env.Scopes!.Single().Wheel = null));

        // Missing center OK slot.
        AssertRejected(Mutate(exportedBytes, env =>
            env.Scopes!.Single().Wheel!.RemoveAll(e => e.Button == "ok")));

        // Wrong number of wheel slots.
        AssertRejected(Mutate(exportedBytes, env => env.Scopes!.Single().Wheel!.RemoveAt(0)));

        // Missing slot key replaced by duplicate.
        AssertRejected(Mutate(exportedBytes, env =>
        {
            var wheel = env.Scopes!.Single().Wheel!;
            wheel[0].Button = wheel[1].Button;
        }));

        // Disallowed actions on a wheel slot.
        AssertRejected(Mutate(exportedBytes, env =>
        {
            env.Scopes!.Single().Wheel![0].Action = nameof(ButtonAction.OpenShortcutWheel);
        }));
        AssertRejected(Mutate(exportedBytes, env =>
        {
            env.Scopes!.Single().Wheel![0].Action = nameof(ButtonAction.DirectPassthrough);
        }));
        AssertRejected(Mutate(exportedBytes, env =>
        {
            env.Scopes!.Single().Wheel![0].Action = nameof(ButtonAction.RepeatSingleClick);
        }));

        // Non single-click trigger on a wheel slot.
        AssertRejected(Mutate(exportedBytes, env =>
        {
            env.Scopes!.Single().Wheel![0].Trigger = "longPress";
        }));

        // Application scopes must not carry a wheel section.
        AssertRejected(Mutate(exportedBytes, env =>
        {
            env.Scopes!.Add(new MappingScopeBackup
            {
                Scope = "code.exe",
                ExecutableName = "Code.exe",
                Bindings = [],
                Wheel = [new MappingBindingBackup { Button = "up", Trigger = "singleClick", Action = nameof(ButtonAction.Copy) }]
            });
        }));
    }

    private static RemoteDevice CreateDevice(string id, RemoteModelType model) => new()
    {
        Id = id,
        Name = model.ToString(),
        ModelType = model,
        Mappings = RemoteDevice.CreateDefaultMappings(model)
    };
}
