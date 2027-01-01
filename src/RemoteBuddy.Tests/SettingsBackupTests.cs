// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Text;
using System.Text.Json;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public sealed class SettingsBackupTests : IDisposable
{
    private readonly string _tempDir;

    public SettingsBackupTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "rb-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void PhrasesV1_ExportAndImportRoundTrip_AlignsStarStringIdsAndPreservesExistingEntries()
    {
        var source = new CommonPhraseStore(Path.Combine(_tempDir, "phrases-src.json"));
        string starId = source.SavePhrase(new CommonPhrase { Label = "星标", Text = "星标短语 " }, null);
        source.Assign(RemoteButton.Custom, starId);
        source.Unassign(RemoteButton.Home);

        byte[] exported = SettingsBackupCodec.EncodePhrases(source.Archive, RemoteModelType.GoogleGY3LE);
        string json = Encoding.UTF8.GetString(exported);
        Assert.Contains("\"kind\": \"phrases\"", json);
        Assert.Contains("\"platform\": \"Windows\"", json);
        Assert.Contains("\"model\": \"google_streamer_voice_remote\"", json);
        Assert.Contains("\"star\"", json);
        Assert.DoesNotContain("\"custom\"", json);

        // Verify macOS-compatible 1-based string ID wire format
        using (var doc = JsonDocument.Parse(json))
        {
            var phrases = doc.RootElement.GetProperty("phrases");
            var firstEntry = phrases.GetProperty("entries")[0];
            Assert.Equal(JsonValueKind.String, firstEntry.GetProperty("id").ValueKind);
            Assert.Equal("1", firstEntry.GetProperty("id").GetString());

            var starBinding = phrases.GetProperty("bindings").GetProperty("star");
            Assert.Equal(JsonValueKind.String, starBinding.ValueKind);
            Assert.True(int.TryParse(starBinding.GetString(), out int parsedId) && parsedId >= 1);
        }

        var dest = new CommonPhraseStore(Path.Combine(_tempDir, "phrases-dst.json"));
        string keptId = dest.SavePhrase(new CommonPhrase { Label = "本地独有", Text = "不应被删除的本地常用语" }, null);
        long rev = dest.Revision;

        var env = SettingsBackupCodec.Decode(exported, BackupKind.Phrases, RemoteModelType.GoogleGY3LE);
        var merge = SettingsBackupCodec.PlanPhraseMerge(dest.Archive, env, RemoteModelType.GoogleGY3LE);
        Assert.Equal(1, merge.Added);
        Assert.Equal(12, merge.Reused);
        Assert.Contains("star", merge.ChangedKeys);
        Assert.NotEmpty(merge.BindingChanges);

        dest.ApplyMerge(merge, rev);

        Assert.Contains(dest.Archive.Entries, e => e.Id == keptId && e.Text == "不应被删除的本地常用语");
        Assert.Equal("星标短语 ", dest.GetPhrase(RemoteButton.Custom)?.Text);
        Assert.Null(dest.GetPhrase(RemoteButton.Home));
    }

    [Fact]
    public void PhrasesV1_ImportsRealMacOSWireSampleAndUnwrapsDiscussionMarkdown()
    {
        // Real macOS SettingsBackup.swift v1 JSON wire format:
        // entries[].id is 1-based string ("1"), bindings maps button key -> string entry id.
        const string macOsSampleJson = """
        {
          "version": 1,
          "kind": "phrases",
          "platform": "macOS",
          "model": "google_streamer_voice_remote",
          "layout": ["down", "home", "left", "mute", "netflix", "ok", "power", "right", "star", "up", "youtube"],
          "phrases": {
            "entries": [
              { "id": "1", "label": "来自 Mac", "text": "跨平台同步短语" },
              { "id": "2", "label": "未绑定词条", "text": "仅存在于库中的常用语" }
            ],
            "bindings": {
              "star": "1"
            },
            "unassigned": ["down", "home", "left", "mute", "netflix", "ok", "power", "right", "up", "youtube"]
          }
        }
        """;

        string pasted = $"<!-- 请按 Ctrl+V 粘贴 -->\n```json\n{macOsSampleJson}\n```\n";
        byte[] unwrapped = SettingsBackupCodec.PastedData(pasted);

        var decoded = SettingsBackupCodec.Decode(unwrapped, BackupKind.Phrases, RemoteModelType.GoogleGY3LE);
        Assert.Equal("macOS", decoded.Platform);

        var store = new CommonPhraseStore(Path.Combine(_tempDir, "phrases-mac.json"));
        var merge = SettingsBackupCodec.PlanPhraseMerge(store.Archive, decoded, RemoteModelType.GoogleGY3LE);
        Assert.Equal(2, merge.Added);
        Assert.Contains("star", merge.ChangedKeys);
        store.ApplyMerge(merge, store.Revision);

        Assert.Equal("跨平台同步短语", store.GetPhrase(RemoteButton.Custom)?.Text);
        Assert.Contains(store.Archive.Entries, e => e.Label == "未绑定词条" && e.Text == "仅存在于库中的常用语");
        Assert.Null(store.GetPhrase(RemoteButton.Home));
    }

    [Fact]
    public void PhrasesV1_RejectsCapacityOverflowAndStaleRevision()
    {
        string path = Path.Combine(_tempDir, "phrases-cap.json");
        var store = new CommonPhraseStore(path);
        var maxEntries = Enumerable.Range(0, CommonPhraseStore.MaximumEntries)
            .Select(i => new CommonPhrase { Id = $"user-{i}", Label = $"L{i}", Text = $"Existing {i}" })
            .ToList();
        store.ImportJson(JsonSerializer.Serialize(new CommonPhraseArchive
        {
            SchemaVersion = 2,
            Entries = maxEntries,
            Bindings = new Dictionary<string, string>()
        }));

        var layout = BackupButtonKeys.GetPhraseLayout(RemoteModelType.XiaomiRC001);
        var incoming = new SettingsBackupEnvelope
        {
            Version = 1,
            Kind = "phrases",
            Platform = "Windows",
            Model = "rc001",
            Layout = layout.ToList(),
            Phrases = new PhraseBackupPayload
            {
                Entries = [new PhraseBackupEntry { Id = "1", Label = "溢出", Text = "Brand New Overflow Entry" }],
                Bindings = new Dictionary<string, string> { ["ok"] = "1" },
                Unassigned = layout.Where(k => k != "ok").ToList()
            }
        };

        var capEx = Assert.Throws<BackupErrorException>(() =>
            SettingsBackupCodec.PlanPhraseMerge(store.Archive, incoming, RemoteModelType.XiaomiRC001));
        Assert.Equal(BackupErrorCode.Capacity, capEx.Code);
        Assert.Equal(1, capEx.Excess);

        // Stale revision check
        var freshStore = new CommonPhraseStore(Path.Combine(_tempDir, "phrases-stale.json"));
        long staleRev = freshStore.Revision;
        var merge = SettingsBackupCodec.PlanPhraseMerge(freshStore.Archive, incoming, RemoteModelType.XiaomiRC001);
        freshStore.SavePhrase(new CommonPhrase { Label = "并发", Text = "并发新增" }, null);

        var staleEx = Assert.Throws<BackupErrorException>(() => freshStore.ApplyMerge(merge, staleRev));
        Assert.Equal(BackupErrorCode.Stale, staleEx.Code);
    }

    [Fact]
    public void MappingsV1_ExportAndImportRoundTrip_PreservesActionsAndPortableAppIdentityWithoutLocalPaths()
    {
        var customApp = new CustomApplicationProfile
        {
            Id = "app-obsidian",
            DisplayName = "Obsidian",
            ExecutablePath = @"C:\Users\alice\AppData\Local\Obsidian\Obsidian.exe"
        };
        var sourceDevice = CreateDevice("dev-src", RemoteModelType.GoogleGY3LE);
        SetMapping(sourceDevice, RemoteButton.Ok, ButtonTrigger.SingleClick, new ConfiguredButtonAction
        {
            Action = ButtonAction.DirectPassthrough,
            PassthroughUsage = 0x2C
        });
        SetMapping(sourceDevice, RemoteButton.Custom, ButtonTrigger.SingleClick, new ConfiguredButtonAction
        {
            Action = ButtonAction.CustomShortcut,
            Shortcut = "Ctrl+Shift+P",
            DeliveryMode = ShortcutDeliveryMode.UsbIpKeyboard
        });
        SetMapping(sourceDevice, RemoteButton.Custom, ButtonTrigger.DoubleClick, new ConfiguredButtonAction
        {
            Action = ButtonAction.CustomShortcutSequence,
            Shortcut = "Ctrl+K",
            SecondaryShortcut = "Ctrl+S",
            SecondaryShortcutDelayMs = 250
        });
        SetMapping(sourceDevice, RemoteButton.YouTube, ButtonTrigger.SingleClick, new ConfiguredButtonAction
        {
            Action = ButtonAction.OpenUrl,
            Url = "https://example.com/docs"
        });
        SetMapping(sourceDevice, RemoteButton.Netflix, ButtonTrigger.SingleClick, new ConfiguredButtonAction
        {
            Action = ButtonAction.TextSnippet,
            Text = "hello snippet"
        });
        SetMapping(sourceDevice, RemoteButton.Home, ButtonTrigger.LongPress, new ConfiguredButtonAction
        {
            Action = ButtonAction.OpenCustomApplication,
            ApplicationProfileId = customApp.Id,
            Arguments = "--vault main"
        });

        sourceDevice.ApplicationButtonProfiles.Add(new ApplicationButtonProfile
        {
            ExecutablePath = @"C:\Users\alice\AppData\Local\Programs\Microsoft VS Code\Code.exe",
            Overrides =
            [
                new ButtonMapping
                {
                    Button = RemoteButton.Back,
                    SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Copy }
                }
            ]
        });

        var exported = MappingBackupCodec.Export(sourceDevice, [customApp]);
        Assert.Empty(exported.OmittedBindings);

        string json = Encoding.UTF8.GetString(exported.Data);
        Assert.DoesNotContain(@"C:\Users\alice", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"Obsidian.exe\"", json);
        Assert.Contains("\"Code.exe\"", json);

        // Import onto another machine with different install paths.
        var destConfig = new ConfigService(Path.Combine(_tempDir, "cfg-dst.json"));
        var destDevice = CreateDevice("dev-dst", RemoteModelType.GoogleGY3LE);
        destConfig.Update(cfg => cfg.Devices.Add(destDevice), save: true);

        var installedApps = new[]
        {
            new InstalledAppDescriptor("Obsidian", @"D:\Tools\Obsidian\Obsidian.exe"),
            new InstalledAppDescriptor("Visual Studio Code", @"D:\Apps\VSCode\Code.exe")
        };

        var envelope = SettingsBackupCodec.Decode(exported.Data, BackupKind.Mappings, destDevice.ModelType);
        var plan = MappingBackupCodec.PlanImport(destDevice, destConfig.Current.CustomApplications, envelope, installedApps);
        Assert.Equal(2, plan.ScopeCount);
        Assert.Equal(1, plan.AppScopeCount);
        Assert.Equal(1, plan.ReplacedScopeCount);
        Assert.Equal(1, plan.CreatedScopeCount);
        Assert.NotEmpty(plan.DiffItems);
        Assert.Single(plan.NewCustomApplications);
        Assert.Equal(@"D:\Tools\Obsidian\Obsidian.exe", plan.NewCustomApplications[0].ExecutablePath);

        MappingBackupCodec.ApplyImport(destConfig, destDevice, plan);

        var reloaded = new ConfigService(Path.Combine(_tempDir, "cfg-dst.json")).Current;
        var reloadedDevice = Assert.Single(reloaded.Devices);
        var okMap = reloadedDevice.Mappings.Single(m => m.Button == RemoteButton.Ok);
        Assert.Equal(ButtonAction.DirectPassthrough, okMap.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal((byte)0x2C, okMap.GetConfiguredAction(ButtonTrigger.SingleClick).PassthroughUsage);

        var starMap = reloadedDevice.Mappings.Single(m => m.Button == RemoteButton.Custom);
        var starSingle = starMap.GetConfiguredAction(ButtonTrigger.SingleClick);
        Assert.Equal(ButtonAction.CustomShortcut, starSingle.Action);
        Assert.Equal("Ctrl+Shift+P", starSingle.Shortcut);
        Assert.Equal(ShortcutDeliveryMode.Standard, starSingle.DeliveryMode);

        var starDouble = starMap.GetConfiguredAction(ButtonTrigger.DoubleClick);
        Assert.Equal(ButtonAction.CustomShortcutSequence, starDouble.Action);
        Assert.Equal("Ctrl+K", starDouble.Shortcut);
        Assert.Equal("Ctrl+S", starDouble.SecondaryShortcut);
        Assert.Equal(250, starDouble.SecondaryShortcutDelayMs);

        var homeLong = reloadedDevice.Mappings.Single(m => m.Button == RemoteButton.Home)
            .GetConfiguredAction(ButtonTrigger.LongPress);
        Assert.Equal(ButtonAction.OpenCustomApplication, homeLong.Action);
        Assert.Equal("--vault main", homeLong.Arguments);
        var linkedApp = Assert.Single(reloaded.CustomApplications);
        Assert.Equal(linkedApp.Id, homeLong.ApplicationProfileId);

        var appProfile = Assert.Single(reloadedDevice.ApplicationButtonProfiles);
        Assert.Equal(@"D:\Apps\VSCode\Code.exe", appProfile.ExecutablePath);
        Assert.Equal(ButtonAction.Copy, appProfile.Overrides.Single(o => o.Button == RemoteButton.Back).SingleClick?.Action);
    }

    [Fact]
    public void MappingsV1_RoundTripsScrollTargets()
    {
        var source = CreateDevice("source", RemoteModelType.GoogleGY3LE);
        SetMapping(source, RemoteButton.Back, ButtonTrigger.SingleClick,
            new ConfiguredButtonAction { Action = ButtonAction.ScrollUp, ScrollAtPointer = true });
        source.ApplicationButtonProfiles.Add(new ApplicationButtonProfile
        {
            ExecutablePath = @"C:\Apps\Code.exe",
            Overrides =
            [
                new ButtonMapping
                {
                    Button = RemoteButton.Back,
                    SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ScrollUp }
                }
            ]
        });

        var exported = MappingBackupCodec.Export(source, []);
        Assert.Empty(exported.OmittedBindings);
        Assert.Contains("\"scrollAtPointer\"", Encoding.UTF8.GetString(exported.Data));
        var path = Path.Combine(_tempDir, "scroll-mapping.json");
        var config = new ConfigService(path);
        var target = CreateDevice("target", source.ModelType);
        config.Update(cfg => cfg.Devices.Add(target), save: true);
        var envelope = SettingsBackupCodec.Decode(exported.Data, BackupKind.Mappings, target.ModelType);
        var plan = MappingBackupCodec.PlanImport(target, [], envelope,
            [new InstalledAppDescriptor("VS Code", @"D:\Tools\Code.exe")]);
        MappingBackupCodec.ApplyImport(config, target, plan);

        var saved = Assert.Single(new ConfigService(path).Current.Devices);
        var global = saved.Mappings.Single(m => m.Button == RemoteButton.Back).GetConfiguredAction(ButtonTrigger.SingleClick);
        Assert.Equal(ButtonAction.ScrollUp, global.Action);
        Assert.True(global.ScrollAtPointer);
        var app = Assert.Single(Assert.Single(saved.ApplicationButtonProfiles).Overrides).SingleClick;
        Assert.Equal(ButtonAction.ScrollUp, app?.Action);
        Assert.False(app!.ScrollAtPointer);
    }

    [Fact]
    public void MappingsV1_RoundTripsVoiceModePositionsWithoutLocalModes()
    {
        var source = CreateDevice("source", RemoteModelType.GoogleGY3LE);
        SetMapping(source, RemoteButton.Back, ButtonTrigger.SingleClick,
            new ConfiguredButtonAction { Action = ButtonAction.SelectVoiceMode, VoiceModeIndex = 0 });
        source.ApplicationButtonProfiles.Add(new ApplicationButtonProfile
        {
            ExecutablePath = @"C:\Apps\Code.exe",
            Overrides =
            [
                new ButtonMapping
                {
                    Button = RemoteButton.Back,
                    SingleClick = new ConfiguredButtonAction { Action = ButtonAction.SelectVoiceMode, VoiceModeIndex = 4 }
                }
            ]
        });

        var exported = MappingBackupCodec.Export(source, []);
        Assert.Empty(exported.OmittedBindings);
        Assert.Contains("\"voiceModeIndex\"", Encoding.UTF8.GetString(exported.Data));
        var path = Path.Combine(_tempDir, "voice-mapping.json");
        var config = new ConfigService(path);
        var target = CreateDevice("target", source.ModelType);
        config.Update(cfg => cfg.Devices.Add(target), save: true);
        var envelope = SettingsBackupCodec.Decode(exported.Data, BackupKind.Mappings, target.ModelType);
        var plan = MappingBackupCodec.PlanImport(target, [], envelope,
            [new InstalledAppDescriptor("VS Code", @"D:\Tools\Code.exe")]);
        Assert.Contains(plan.DiffItems, item => item.NewSummary.EndsWith(" 5", StringComparison.Ordinal));
        MappingBackupCodec.ApplyImport(config, target, plan);

        var saved = Assert.Single(new ConfigService(path).Current.Devices);
        var global = saved.Mappings.Single(m => m.Button == RemoteButton.Back).GetConfiguredAction(ButtonTrigger.SingleClick);
        Assert.Equal(ButtonAction.SelectVoiceMode, global.Action);
        Assert.Equal(0, global.VoiceModeIndex);
        var app = Assert.Single(Assert.Single(saved.ApplicationButtonProfiles).Overrides).SingleClick;
        Assert.Equal(ButtonAction.SelectVoiceMode, app?.Action);
        Assert.Equal(4, app?.VoiceModeIndex);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    [InlineData(VoiceInputModes.Limit)]
    public void MappingsV1_OmitsInvalidVoiceModeOnExportAndRejectsItOnImport(int? index)
    {
        var device = CreateDevice("device", RemoteModelType.XiaomiRC001);
        SetMapping(device, RemoteButton.Menu, ButtonTrigger.SingleClick,
            new ConfiguredButtonAction { Action = ButtonAction.SelectVoiceMode, VoiceModeIndex = index });
        var exported = MappingBackupCodec.Export(device, []);
        Assert.Single(exported.OmittedBindings);
        var envelope = SettingsBackupCodec.Decode(exported.Data, BackupKind.Mappings, device.ModelType);
        var binding = Assert.Single(envelope.Scopes!).Bindings.Single(b => b.Button == "menu" && b.Trigger == "singleClick");
        Assert.Equal(nameof(ButtonAction.Disabled), binding.Action);
        Assert.Null(binding.VoiceModeIndex);

        binding.Action = nameof(ButtonAction.SelectVoiceMode);
        binding.VoiceModeIndex = index;
        var error = Assert.Throws<BackupErrorException>(() => MappingBackupCodec.PlanImport(device, [], envelope, []));
        Assert.Equal(BackupErrorCode.InvalidContent, error.Code);
    }

    [Fact]
    public void MappingsV1_SelectiveScopeExportAndImport_PreservesUnselectedGlobalAndAppScopes()
    {
        var sourceDevice = CreateDevice("dev-sel-src", RemoteModelType.XiaomiRC001);
        SetMapping(sourceDevice, RemoteButton.Menu, ButtonTrigger.SingleClick, new ConfiguredButtonAction
        {
            Action = ButtonAction.Copy
        });
        sourceDevice.ApplicationButtonProfiles.Add(new ApplicationButtonProfile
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
        sourceDevice.ApplicationButtonProfiles.Add(new ApplicationButtonProfile
        {
            ExecutablePath = @"C:\Apps\Chrome.exe",
            Overrides =
            [
                new ButtonMapping
                {
                    Button = RemoteButton.Home,
                    SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Copy }
                }
            ]
        });

        var exportScopes = MappingBackupCodec.InspectExportScopes(sourceDevice, []);
        Assert.Equal(3, exportScopes.Count);
        Assert.Equal("*", exportScopes[0].ScopeId);

        // Empty selection is rejected.
        var emptyEx = Assert.Throws<BackupErrorException>(() =>
            MappingBackupCodec.Export(sourceDevice, [], selectedScopeIds: new HashSet<string>()));
        Assert.Equal(BackupErrorCode.EmptySelection, emptyEx.Code);

        // Export only the VS Code scope (without global "*").
        var codeScopeId = exportScopes.Single(s => s.DisplayName.Contains("Code", StringComparison.OrdinalIgnoreCase)).ScopeId;
        var appOnlyExport = MappingBackupCodec.Export(sourceDevice, [], selectedScopeIds: new HashSet<string> { codeScopeId });
        Assert.Equal(1, appOnlyExport.ScopeCount);

        // Target device has its own global Menu=Paste and existing Chrome profile.
        var destConfig = new ConfigService(Path.Combine(_tempDir, "cfg-sel-dst.json"));
        var destDevice = CreateDevice("dev-sel-dst", RemoteModelType.XiaomiRC001);
        SetMapping(destDevice, RemoteButton.Menu, ButtonTrigger.SingleClick, new ConfiguredButtonAction
        {
            Action = ButtonAction.Paste
        });
        destDevice.ApplicationButtonProfiles.Add(new ApplicationButtonProfile
        {
            ExecutablePath = @"D:\Browser\Chrome.exe",
            Overrides =
            [
                new ButtonMapping
                {
                    Button = RemoteButton.Home,
                    SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Paste }
                }
            ]
        });
        destConfig.Update(cfg => cfg.Devices.Add(destDevice), save: true);

        var installedApps = new[]
        {
            new InstalledAppDescriptor("VS Code", @"D:\Tools\Code.exe"),
            new InstalledAppDescriptor("Chrome", @"D:\Browser\Chrome.exe")
        };

        var appOnlyEnv = SettingsBackupCodec.Decode(appOnlyExport.Data, BackupKind.Mappings, destDevice.ModelType);
        var importScopes = MappingBackupCodec.InspectImportScopes(destDevice, appOnlyEnv);
        Assert.Single(importScopes);
        Assert.False(importScopes[0].ExistsOnTarget);

        var plan = MappingBackupCodec.PlanImport(destDevice, [], appOnlyEnv, installedApps);
        Assert.False(plan.ReplaceGlobal);
        Assert.Equal(0, plan.ReplacedScopeCount);
        Assert.Equal(1, plan.CreatedScopeCount);

        // Unknown scope ID in selectedScopeIds is rejected as InvalidContent.
        var unknownScopeEx = Assert.Throws<BackupErrorException>(() =>
            MappingBackupCodec.PlanImport(destDevice, [], appOnlyEnv, installedApps, new HashSet<string> { "nonexistent.exe" }));
        Assert.Equal(BackupErrorCode.InvalidContent, unknownScopeEx.Code);

        // Export rejects Unknown remote model.
        var unknownDevice = CreateDevice("dev-unknown-exp", RemoteModelType.Unknown);
        var unknownModelEx = Assert.Throws<BackupErrorException>(() =>
            MappingBackupCodec.Export(unknownDevice, []));
        Assert.Equal(BackupErrorCode.LayoutMismatch, unknownModelEx.Code);

        MappingBackupCodec.ApplyImport(destConfig, destDevice, plan);

        var reloadedDevice = Assert.Single(new ConfigService(Path.Combine(_tempDir, "cfg-sel-dst.json")).Current.Devices);
        // Existing global mapping is untouched.
        Assert.Equal(
            ButtonAction.Paste,
            reloadedDevice.Mappings.Single(m => m.Button == RemoteButton.Menu).GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        // Existing Chrome profile is untouched, and Code profile was added.
        Assert.Equal(3, reloadedDevice.ApplicationButtonProfiles.Count);
        Assert.Contains(reloadedDevice.ApplicationButtonProfiles, p => p.Preset == PresetApplication.Edge);
        Assert.Contains(reloadedDevice.ApplicationButtonProfiles, p => p.ExecutablePath.EndsWith("Chrome.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(reloadedDevice.ApplicationButtonProfiles, p => p.ExecutablePath.EndsWith("Code.exe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void MappingsV1_RejectsPartialGlobalScopeAndDetectsStaleStateOnApply()
    {
        var sourceDevice = CreateDevice("dev-stale-src", RemoteModelType.XiaomiRC001);
        SetMapping(sourceDevice, RemoteButton.Menu, ButtonTrigger.SingleClick, new ConfiguredButtonAction
        {
            Action = ButtonAction.Copy
        });

        byte[] exportedBytes = MappingBackupCodec.Export(sourceDevice, []).Data;
        var env = SettingsBackupCodec.Decode(exportedBytes, BackupKind.Mappings, RemoteModelType.XiaomiRC001);

        // Remove one global singleClick binding to verify partial global scope is rejected.
        var brokenGlobal = env.Scopes!.Single();
        brokenGlobal.Bindings.RemoveAll(b => b.Button == "menu" && b.Trigger == "singleClick");
        var destDevice = CreateDevice("dev-stale-dst", RemoteModelType.XiaomiRC001);
        var invalidEx = Assert.Throws<BackupErrorException>(() =>
            MappingBackupCodec.PlanImport(destDevice, [], env, []));
        Assert.Equal(BackupErrorCode.InvalidContent, invalidEx.Code);

        // Stale check: mutate device after PlanImport and verify ApplyImport throws Stale.
        var cleanEnv = SettingsBackupCodec.Decode(exportedBytes, BackupKind.Mappings, RemoteModelType.XiaomiRC001);
        var config = new ConfigService(Path.Combine(_tempDir, "cfg-stale.json"));
        config.Update(cfg => cfg.Devices.Add(destDevice), save: true);

        var plan = MappingBackupCodec.PlanImport(destDevice, config.Current.CustomApplications, cleanEnv, []);

        // Concurrent mutation on target device.
        config.Update(cfg =>
        {
            var dev = cfg.Devices.Single();
            SetMapping(dev, RemoteButton.Home, ButtonTrigger.SingleClick, new ConfiguredButtonAction
            {
                Action = ButtonAction.Paste
            });
        }, save: true);

        var staleEx = Assert.Throws<BackupErrorException>(() =>
            MappingBackupCodec.ApplyImport(config, destDevice, plan));
        Assert.Equal(BackupErrorCode.Stale, staleEx.Code);
        // Verify menu was not overwritten by the aborted import.
        Assert.NotEqual(
            ButtonAction.Copy,
            config.Current.Devices.Single().Mappings.Single(m => m.Button == RemoteButton.Menu)
                .GetConfiguredAction(ButtonTrigger.SingleClick).Action);
    }

    [Fact]
    public void MappingsV1_IncompleteBindingsAreOmittedAndGlobalSingleClickDowngradesToDisabled()
    {
        var device = CreateDevice("dev-omit", RemoteModelType.XiaomiRC001);
        SetMapping(device, RemoteButton.Menu, ButtonTrigger.SingleClick, new ConfiguredButtonAction
        {
            Action = ButtonAction.OpenUrl,
            Url = "" // incomplete
        });
        SetMapping(device, RemoteButton.Menu, ButtonTrigger.DoubleClick, new ConfiguredButtonAction
        {
            Action = ButtonAction.TextSnippet,
            Text = "   " // incomplete
        });

        var result = MappingBackupCodec.Export(device, []);
        Assert.Equal(2, result.OmittedBindings.Count);
        Assert.All(result.OmittedBindings, b => Assert.Contains("/", b.DiagnosticToken));

        var env = SettingsBackupCodec.Decode(result.Data, BackupKind.Mappings, RemoteModelType.XiaomiRC001);
        var global = Assert.Single(env.Scopes!);
        var menuSingle = global.Bindings.Single(b => b.Button == "menu" && b.Trigger == "singleClick");
        Assert.Equal(nameof(ButtonAction.Disabled), menuSingle.Action);
        Assert.DoesNotContain(global.Bindings, b => b.Button == "menu" && b.Trigger == "doubleClick");
    }

    [Fact]
    public void Decode_ValidatesPlatformModelCompatibilityLayoutVersionAndKind()
    {
        var rc001 = CreateDevice("dev-mi", RemoteModelType.XiaomiRC001);
        byte[] rc001Bytes = MappingBackupCodec.Export(rc001, []).Data;

        // RC001 <-> RC003 are interchangeable.
        var rc003Decoded = SettingsBackupCodec.Decode(rc001Bytes, BackupKind.Mappings, RemoteModelType.XiaomiRC003);
        Assert.Equal("rc001", rc003Decoded.Model);

        // G9N9N <-> ZTKA-IR57 are interchangeable.
        var g9 = CreateDevice("dev-g9", RemoteModelType.GoogleG9N9N);
        byte[] g9Bytes = MappingBackupCodec.Export(g9, []).Data;
        var ztkaDecoded = SettingsBackupCodec.Decode(g9Bytes, BackupKind.Mappings, RemoteModelType.GoogleZTKAIR57);
        Assert.Equal("chromecast_voice_remote", ztkaDecoded.Model);

        // Wrong kind
        var wrongKind = Assert.Throws<BackupErrorException>(() =>
            SettingsBackupCodec.Decode(rc001Bytes, BackupKind.Phrases, RemoteModelType.XiaomiRC001));
        Assert.Equal(BackupErrorCode.WrongKind, wrongKind.Code);

        // Wrong model
        var wrongModel = Assert.Throws<BackupErrorException>(() =>
            SettingsBackupCodec.Decode(rc001Bytes, BackupKind.Mappings, RemoteModelType.GoogleGY3LE));
        Assert.Equal(BackupErrorCode.WrongModel, wrongModel.Code);

        // Wrong platform (macOS mappings rejected on Windows)
        string macJson = Encoding.UTF8.GetString(rc001Bytes).Replace("\"platform\": \"Windows\"", "\"platform\": \"macOS\"");
        var wrongPlatform = Assert.Throws<BackupErrorException>(() =>
            SettingsBackupCodec.Decode(Encoding.UTF8.GetBytes(macJson), BackupKind.Mappings, RemoteModelType.XiaomiRC001));
        Assert.Equal(BackupErrorCode.WrongPlatform, wrongPlatform.Code);
        Assert.Equal("macOS", wrongPlatform.ActualPlatform);

        // Unsupported version
        string v99Json = Encoding.UTF8.GetString(rc001Bytes).Replace("\"version\": 1", "\"version\": 99");
        var wrongVersion = Assert.Throws<BackupErrorException>(() =>
            SettingsBackupCodec.Decode(Encoding.UTF8.GetBytes(v99Json), BackupKind.Mappings, RemoteModelType.XiaomiRC001));
        Assert.Equal(BackupErrorCode.UnsupportedVersion, wrongVersion.Code);
        Assert.Equal(99, wrongVersion.Version);

        // Layout mismatch
        var badLayoutEnv = SettingsBackupCodec.Decode(rc001Bytes, BackupKind.Mappings, RemoteModelType.XiaomiRC001);
        Assert.True(badLayoutEnv.Layout.Remove("power"));
        byte[] badLayoutBytes = JsonSerializer.SerializeToUtf8Bytes(badLayoutEnv);
        var layoutMismatch = Assert.Throws<BackupErrorException>(() =>
            SettingsBackupCodec.Decode(badLayoutBytes, BackupKind.Mappings, RemoteModelType.XiaomiRC001));
        Assert.Equal(BackupErrorCode.LayoutMismatch, layoutMismatch.Code);
    }

    [Fact]
    public void MappingsV1_UnresolvedAppThrowsAndApplyImportRollsBackOnSaveFailure()
    {
        var sourceDevice = CreateDevice("dev-app", RemoteModelType.XiaomiRC001);
        var missingApp = new CustomApplicationProfile
        {
            Id = "app-missing",
            DisplayName = "MissingEditor",
            ExecutablePath = @"C:\Tools\MissingEditor.exe"
        };
        SetMapping(sourceDevice, RemoteButton.Menu, ButtonTrigger.SingleClick, new ConfiguredButtonAction
        {
            Action = ButtonAction.OpenCustomApplication,
            ApplicationProfileId = missingApp.Id
        });

        byte[] bytes = MappingBackupCodec.Export(sourceDevice, [missingApp]).Data;
        var env = SettingsBackupCodec.Decode(bytes, BackupKind.Mappings, RemoteModelType.XiaomiRC001);

        var targetDevice = CreateDevice("dev-target", RemoteModelType.XiaomiRC001);
        var unresolved = Assert.Throws<BackupErrorException>(() =>
            MappingBackupCodec.PlanImport(targetDevice, [], env, installedApplications: []));
        Assert.Equal(BackupErrorCode.UnresolvedApp, unresolved.Code);
        Assert.Equal("MissingEditor", unresolved.AppName);

        // Rollback when disk save fails (config path replaced by a directory)
        string cfgPath = Path.Combine(_tempDir, "cfg-rollback.json");
        var config = new ConfigService(cfgPath);
        config.Update(cfg => cfg.Devices.Add(targetDevice), save: true);
        var originalMenuAction = targetDevice.Mappings.Single(m => m.Button == RemoteButton.Menu)
            .GetConfiguredAction(ButtonTrigger.SingleClick).Action;

        var cleanSource = CreateDevice("dev-clean", RemoteModelType.XiaomiRC001);
        SetMapping(cleanSource, RemoteButton.Menu, ButtonTrigger.SingleClick, new ConfiguredButtonAction
        {
            Action = ButtonAction.Copy
        });
        var cleanEnv = SettingsBackupCodec.Decode(
            MappingBackupCodec.Export(cleanSource, []).Data,
            BackupKind.Mappings,
            RemoteModelType.XiaomiRC001);
        var plan = MappingBackupCodec.PlanImport(targetDevice, [], cleanEnv, []);

        File.Delete(cfgPath);
        Directory.CreateDirectory(cfgPath);

        var saveEx = Assert.Throws<BackupErrorException>(() => MappingBackupCodec.ApplyImport(config, targetDevice, plan));
        Assert.Equal(BackupErrorCode.Save, saveEx.Code);
        Assert.Equal(
            originalMenuAction,
            config.Current.Devices.Single().Mappings.Single(m => m.Button == RemoteButton.Menu)
                .GetConfiguredAction(ButtonTrigger.SingleClick).Action);
    }

    [Fact]
    public void BuildShareUrlAndDefaultFileName_FormatExpectedValues()
    {
        string fileName = SettingsBackupCodec.BuildDefaultFileName(
            BackupKind.Phrases,
            RemoteModelType.GoogleG9N9N,
            new DateTime(2026, 4, 20));
        Assert.Equal("remote-buddy-phrases-chromecast_voice_remote-20260420.json", fileName);

        string longTopic = new string('A', 200);
        string url = SettingsBackupCodec.BuildShareUrl(
            BackupKind.Mappings,
            RemoteModelType.GoogleGY3LE,
            longTopic,
            "Press Ctrl+V here");

        Assert.StartsWith(SettingsBackupConstants.DiscussionsNewUrl + "?", url);
        Assert.Contains("category=" + Uri.EscapeDataString("按键映射-windows"), url);
        Assert.Contains("Ctrl%2BV", url);

        // Extract decoded title and verify <= 150 chars with trailing ellipsis.
        var uri = new Uri(url);
        var queryParts = uri.Query.TrimStart('?').Split('&')
            .Select(p => p.Split('=', 2))
            .ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        Assert.Equal(150, queryParts["title"].Length);
        Assert.StartsWith("[Windows] [GY3LE] ", queryParts["title"]);
        Assert.EndsWith("…", queryParts["title"]);
    }

    [Fact]
    public void CommonPhrasesViewModel_CanOpenBackupRequiresSelectedKnownRemote()
    {
        var store = new CommonPhraseStore(Path.Combine(_tempDir, "vm-can-backup.json"));
        RemoteDevice? current = null;
        var vm = new CommonPhrasesViewModel(
            store,
            () => current?.ModelType,
            () => { },
            () => current);

        Assert.False(vm.CanOpenBackup);

        current = CreateDevice("dev-unknown", RemoteModelType.Unknown);
        vm.Refresh();
        Assert.False(vm.CanOpenBackup);

        current = CreateDevice("dev-valid", RemoteModelType.GoogleGY3LE);
        vm.Refresh();
        Assert.True(vm.CanOpenBackup);
    }

    [Fact]
    public void BackupDialogViewModel_ExportImportScopeToggleAndClipboardErrorWorkEndToEnd()
    {
        var store = new CommonPhraseStore(Path.Combine(_tempDir, "vm-phrases.json"));
        var device = CreateDevice("dev-vm", RemoteModelType.GoogleGY3LE);

        var exportVm = BackupDialogViewModel.ForPhrases(store, device, BackupDialogMode.Export);
        Assert.True(exportVm.IsExportMode);
        Assert.True(exportVm.CanExport);
        Assert.NotEmpty(exportVm.ExportJsonText);
        Assert.False(exportVm.IsTooLargeToShare);

        exportVm.MarkClipboardError();
        Assert.True(exportVm.HasError);
        Assert.False(exportVm.HasStatus);

        string savedFile = Path.Combine(_tempDir, "exported-phrases.json");
        exportVm.SaveExportToFile(savedFile);
        Assert.True(File.Exists(savedFile));
        Assert.False(exportVm.HasError);

        var shareVm = BackupDialogViewModel.ForPhrases(store, device, BackupDialogMode.Share);
        shareVm.ShareTopic = "Coding Prompts";
        Assert.True(shareVm.CanShare);
        Assert.Equal("常用语分享", shareVm.ShareCategoryText);
        Assert.Equal("[Windows] [GY3LE] Coding Prompts", shareVm.ShareTitlePreview);
        Assert.Contains("category=", shareVm.BuildShareUrl());

        var destStore = new CommonPhraseStore(Path.Combine(_tempDir, "vm-phrases-dst.json"));
        var importVm = BackupDialogViewModel.ForPhrases(destStore, device, BackupDialogMode.Import);
        importVm.LoadFromFile(savedFile);
        Assert.True(importVm.HasPreview);
        Assert.True(importVm.CanConfirmImport);
        Assert.True(importVm.ConfirmImport());
        Assert.True(importVm.ImportSucceeded);

        // Mapping dialog scope toggling
        var cfg = new ConfigService(Path.Combine(_tempDir, "vm-mappings.json"));
        cfg.Update(c => c.Devices.Add(device), save: true);
        var mapExportVm = BackupDialogViewModel.ForMappings(cfg, device, BackupDialogMode.Export, () => []);
        Assert.True(mapExportVm.ShowExportScopeSelector);
        Assert.True(mapExportVm.CanExport);

        mapExportVm.SelectNoExportScopes();
        Assert.False(mapExportVm.CanExport);
        Assert.True(mapExportVm.HasError);

        mapExportVm.SelectAllExportScopes();
        Assert.True(mapExportVm.CanExport);
        Assert.False(mapExportVm.HasError);
    }

    private static RemoteDevice CreateDevice(string id, RemoteModelType model) => new()
    {
        Id = id,
        Name = model.ToString(),
        ModelType = model,
        Mappings = RemoteDevice.CreateDefaultMappings(model)
    };

    private static void SetMapping(
        RemoteDevice device,
        RemoteButton button,
        ButtonTrigger trigger,
        ConfiguredButtonAction action)
    {
        var mapping = device.Mappings.FirstOrDefault(m => m.Button == button);
        if (mapping == null)
        {
            mapping = new ButtonMapping { Button = button };
            device.Mappings.Add(mapping);
        }
        mapping.SetConfiguredAction(trigger, action);
    }
}
