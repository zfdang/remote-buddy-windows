// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Text.Json.Serialization;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Config;

public sealed record InstalledAppDescriptor(
    string DisplayName,
    string ExecutablePath,
    string? PackageFamilyName = null,
    string? ApplicationUserModelId = null);

public sealed class PortableAppIdentity
{
    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = string.Empty;

    [JsonPropertyName("packageFamilyName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PackageFamilyName { get; set; }

    [JsonPropertyName("applicationUserModelId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ApplicationUserModelId { get; set; }

    [JsonPropertyName("executableName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExecutableName { get; set; }
}

public sealed class MappingBindingBackup
{
    [JsonPropertyName("button")]
    public string Button { get; set; } = string.Empty;

    [JsonPropertyName("trigger")]
    public string Trigger { get; set; } = string.Empty;

    [JsonPropertyName("action")]
    public string Action { get; set; } = string.Empty;

    [JsonPropertyName("shortcut")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Shortcut { get; set; }

    [JsonPropertyName("secondaryShortcut")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SecondaryShortcut { get; set; }

    [JsonPropertyName("secondaryShortcutDelayMs")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SecondaryShortcutDelayMs { get; set; }

    [JsonPropertyName("deliveryMode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DeliveryMode { get; set; }

    [JsonPropertyName("text")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; set; }

    [JsonPropertyName("url")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Url { get; set; }

    [JsonPropertyName("arguments")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Arguments { get; set; }

    [JsonPropertyName("passthroughUsage")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte? PassthroughUsage { get; set; }

    [JsonPropertyName("launchApp")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PortableAppIdentity? LaunchApp { get; set; }
}

public sealed class MappingScopeBackup
{
    public const string GlobalScopeId = "*";

    [JsonPropertyName("scope")]
    public string Scope { get; set; } = GlobalScopeId;

    [JsonPropertyName("displayName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DisplayName { get; set; }

    [JsonPropertyName("packageFamilyName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PackageFamilyName { get; set; }

    [JsonPropertyName("executableName")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExecutableName { get; set; }

    [JsonPropertyName("bindings")]
    public List<MappingBindingBackup> Bindings { get; set; } = [];
}

public sealed record OmittedMappingBinding(
    string ScopeLabel,
    RemoteButton Button,
    ButtonTrigger Trigger,
    ButtonAction Action);

public sealed class MappingExportResult
{
    public byte[] Data { get; init; } = [];
    public IReadOnlyList<OmittedMappingBinding> OmittedBindings { get; init; } = [];
    public int ScopeCount { get; init; }
    public int BindingCount { get; init; }
}

public sealed class MappingImportPlan
{
    public List<ButtonMapping> GlobalMappings { get; init; } = [];
    public List<ApplicationButtonProfile> ApplicationProfiles { get; init; } = [];
    public List<CustomApplicationProfile> NewCustomApplications { get; init; } = [];
    public int ScopeCount { get; init; }
    public int AppScopeCount { get; init; }
    public int ChangedBindingCount { get; init; }
}

public static class MappingBackupCodec
{
    private static readonly ButtonTrigger[] AllTriggers =
    [
        ButtonTrigger.SingleClick,
        ButtonTrigger.DoubleClick,
        ButtonTrigger.LongPress
    ];

    public static MappingExportResult Export(
        RemoteDevice device,
        IReadOnlyList<CustomApplicationProfile>? customApplications)
    {
        ArgumentNullException.ThrowIfNull(device);
        var customApps = customApplications ?? [];
        var customAppById = customApps.ToDictionary(a => a.Id, StringComparer.Ordinal);
        var supportedButtons = BackupButtonKeys.GetMappingButtons(device.ModelType);
        var layout = BackupButtonKeys.GetMappingLayout(device.ModelType);
        var deviceMappings = (device.Mappings ?? []).ToDictionary(m => m.Button);

        var scopes = new List<MappingScopeBackup>();
        var omitted = new List<OmittedMappingBinding>();
        int totalBindings = 0;

        // 1. Global scope ("*")
        var globalBindings = new List<MappingBindingBackup>();
        foreach (var button in supportedButtons)
        {
            string? v1Key = BackupButtonKeys.ToV1Key(button);
            if (v1Key == null) continue;

            var mapping = deviceMappings.TryGetValue(button, out var found)
                ? found
                : new ButtonMapping { Button = button };
            bool singleClickOnly = RemoteDevice.IsSingleClickOnlyButton(device.ModelType, button);
            var singleAction = mapping.GetConfiguredAction(ButtonTrigger.SingleClick);
            bool singleIsPassthrough = singleAction.Action == ButtonAction.DirectPassthrough &&
                                       ButtonActionCatalog.SupportsDirectPassthrough(button);

            foreach (var trigger in AllTriggers)
            {
                if (singleClickOnly && trigger != ButtonTrigger.SingleClick) continue;
                if (singleIsPassthrough && trigger != ButtonTrigger.SingleClick) continue;

                var action = mapping.GetConfiguredAction(trigger);
                if (TryBuildBindingBackup(v1Key, button, trigger, action, singleAction, customAppById, out var exported))
                {
                    if (exported != null)
                    {
                        globalBindings.Add(exported);
                        totalBindings++;
                    }
                }
                else
                {
                    omitted.Add(new OmittedMappingBinding(MappingScopeBackup.GlobalScopeId, button, trigger, action.Action));
                    if (trigger == ButtonTrigger.SingleClick)
                    {
                        globalBindings.Add(new MappingBindingBackup
                        {
                            Button = v1Key,
                            Trigger = ToTriggerWire(trigger),
                            Action = nameof(ButtonAction.Disabled)
                        });
                        totalBindings++;
                    }
                }
            }
        }

        globalBindings.Sort(CompareBindings);
        scopes.Add(new MappingScopeBackup
        {
            Scope = MappingScopeBackup.GlobalScopeId,
            Bindings = globalBindings
        });

        // 2. Per-application override scopes
        var supportedSet = supportedButtons.ToHashSet();
        foreach (var profile in device.ApplicationButtonProfiles ?? [])
        {
            if (profile == null) continue;
            string? pfn = NormalizeOptional(profile.PackageFamilyName)
                ?? ApplicationButtonProfile.GetPackageFamilyNameFromPath(profile.ExecutablePath);
            string? exeName = ExtractFileName(profile.ExecutablePath);
            if (pfn == null && exeName == null) continue;

            string scopeId = pfn ?? exeName!.ToLowerInvariant();
            string displayName = !string.IsNullOrWhiteSpace(exeName)
                ? Path.GetFileNameWithoutExtension(exeName)
                : scopeId;

            var appBindings = new List<MappingBindingBackup>();
            foreach (var ov in profile.Overrides ?? [])
            {
                if (!supportedSet.Contains(ov.Button)) continue;
                string? v1Key = BackupButtonKeys.ToV1Key(ov.Button);
                if (v1Key == null) continue;

                bool singleClickOnly = RemoteDevice.IsSingleClickOnlyButton(device.ModelType, ov.Button);
                var inherited = deviceMappings.TryGetValue(ov.Button, out var baseMap)
                    ? baseMap
                    : new ButtonMapping { Button = ov.Button };
                var effectiveSingle = ov.SingleClick ?? inherited.GetConfiguredAction(ButtonTrigger.SingleClick);

                foreach (var trigger in AllTriggers)
                {
                    if (singleClickOnly && trigger != ButtonTrigger.SingleClick) continue;
                    var overrideAction = trigger switch
                    {
                        ButtonTrigger.SingleClick => ov.SingleClick,
                        ButtonTrigger.DoubleClick => ov.DoubleClick,
                        ButtonTrigger.LongPress => ov.LongPress,
                        _ => null
                    };
                    if (overrideAction == null) continue;

                    if (TryBuildBindingBackup(v1Key, ov.Button, trigger, overrideAction, effectiveSingle, customAppById, out var exported))
                    {
                        if (exported != null)
                        {
                            appBindings.Add(exported);
                            totalBindings++;
                        }
                    }
                    else
                    {
                        omitted.Add(new OmittedMappingBinding(displayName, ov.Button, trigger, overrideAction.Action));
                    }
                }
            }

            if (appBindings.Count == 0) continue;

            appBindings.Sort(CompareBindings);
            scopes.Add(new MappingScopeBackup
            {
                Scope = scopeId,
                DisplayName = displayName,
                PackageFamilyName = pfn,
                ExecutableName = exeName,
                Bindings = appBindings
            });
        }

        var envelope = new SettingsBackupEnvelope
        {
            Version = SettingsBackupConstants.CurrentVersion,
            Kind = BackupKind.Mappings.ToWireValue(),
            Platform = SettingsBackupConstants.PlatformWindows,
            Model = RemoteBackupModel.ToBackupModelId(device.ModelType),
            Layout = layout.ToList(),
            Scopes = scopes,
            Website = SettingsBackupConstants.ExportWebsite,
            Github = SettingsBackupConstants.ExportGithub
        };

        if (omitted.Count > 0)
        {
            AppLogger.Warn(
                $"BACKUP OMITTED {omitted.Count} incomplete binding(s) during mapping export for model={envelope.Model}",
                "SettingsBackup");
        }

        return new MappingExportResult
        {
            Data = SettingsBackupCodec.SerializeEnvelope(envelope),
            OmittedBindings = omitted,
            ScopeCount = scopes.Count,
            BindingCount = totalBindings
        };
    }

    public static MappingImportPlan PlanImport(
        RemoteDevice targetDevice,
        IReadOnlyList<CustomApplicationProfile>? existingCustomApplications,
        SettingsBackupEnvelope backup,
        IReadOnlyList<InstalledAppDescriptor>? installedApplications)
    {
        ArgumentNullException.ThrowIfNull(targetDevice);
        ArgumentNullException.ThrowIfNull(backup);

        if (backup.Scopes is not { Count: > 0 } scopes)
        {
            throw new BackupErrorException(BackupErrorCode.InvalidContent);
        }

        var layoutSet = new HashSet<string>(BackupButtonKeys.GetMappingLayout(targetDevice.ModelType), StringComparer.Ordinal);
        var existingApps = existingCustomApplications ?? [];
        var installed = installedApplications ?? [];
        var newCustomApps = new List<CustomApplicationProfile>();

        var seenScopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        MappingScopeBackup? globalScope = null;
        var appScopes = new List<MappingScopeBackup>();

        foreach (var scope in scopes)
        {
            if (scope == null || string.IsNullOrWhiteSpace(scope.Scope) || scope.Bindings == null)
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }

            string scopeKey = scope.Scope.Trim();
            if (!seenScopes.Add(scopeKey))
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }

            if (string.Equals(scopeKey, MappingScopeBackup.GlobalScopeId, StringComparison.Ordinal))
            {
                globalScope = scope;
            }
            else
            {
                appScopes.Add(scope);
            }
        }

        if (globalScope == null)
        {
            throw new BackupErrorException(BackupErrorCode.InvalidContent);
        }

        // Build global mappings (start from all buttons Disabled, apply incoming bindings).
        var supportedButtons = BackupButtonKeys.GetMappingButtons(targetDevice.ModelType);
        var globalByButton = supportedButtons.ToDictionary(
            b => b,
            b => new ButtonMapping
            {
                Button = b,
                SingleClick = ConfiguredButtonAction.Disabled,
                DoubleClick = ConfiguredButtonAction.Disabled,
                LongPress = ConfiguredButtonAction.Disabled
            });

        ApplyScopeBindings(
            globalScope.Bindings,
            layoutSet,
            targetDevice.ModelType,
            existingApps,
            installed,
            newCustomApps,
            (button, trigger, configured) =>
            {
                globalByButton[button].SetConfiguredAction(trigger, configured);
            });

        // Validate RepeatSingleClick in global scope now that SingleClick is populated.
        foreach (var mapping in globalByButton.Values)
        {
            var single = mapping.GetConfiguredAction(ButtonTrigger.SingleClick);
            var longPress = mapping.GetConfiguredAction(ButtonTrigger.LongPress);
            if (longPress.Action == ButtonAction.RepeatSingleClick && !ButtonActionCatalog.CanRepeatOnHold(single))
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }
        }

        // Build per-app override profiles.
        var resolvedProfiles = new List<ApplicationButtonProfile>();
        foreach (var appScope in appScopes)
        {
            var (execPath, pfn) = ResolveAppScopeIdentity(appScope, targetDevice.ApplicationButtonProfiles, installed);

            var overridesByButton = new Dictionary<RemoteButton, ButtonMapping>();
            ApplyScopeBindings(
                appScope.Bindings,
                layoutSet,
                targetDevice.ModelType,
                existingApps,
                installed,
                newCustomApps,
                (button, trigger, configured) =>
                {
                    if (!overridesByButton.TryGetValue(button, out var ov))
                    {
                        ov = new ButtonMapping { Button = button };
                        overridesByButton[button] = ov;
                    }
                    switch (trigger)
                    {
                        case ButtonTrigger.SingleClick:
                            ov.SingleClick = configured;
                            break;
                        case ButtonTrigger.DoubleClick:
                            ov.DoubleClick = configured;
                            break;
                        case ButtonTrigger.LongPress:
                            ov.LongPress = configured;
                            break;
                    }
                });

            // Prune overrides that match global scope.
            var pruned = new List<ButtonMapping>();
            foreach (var ov in overridesByButton.Values)
            {
                var inherited = globalByButton[ov.Button];
                if (ov.SingleClick != null && ov.SingleClick.Equals(inherited.GetConfiguredAction(ButtonTrigger.SingleClick)))
                    ov.SingleClick = null;
                if (ov.DoubleClick != null && ov.DoubleClick.Equals(inherited.GetConfiguredAction(ButtonTrigger.DoubleClick)))
                    ov.DoubleClick = null;
                if (ov.LongPress != null && ov.LongPress.Equals(inherited.GetConfiguredAction(ButtonTrigger.LongPress)))
                    ov.LongPress = null;

                var effectiveSingle = ov.SingleClick ?? inherited.GetConfiguredAction(ButtonTrigger.SingleClick);
                if (ov.LongPress?.Action == ButtonAction.RepeatSingleClick && !ButtonActionCatalog.CanRepeatOnHold(effectiveSingle))
                {
                    throw new BackupErrorException(BackupErrorCode.InvalidContent);
                }

                if (ov.SingleClick != null || ov.DoubleClick != null || ov.LongPress != null)
                {
                    pruned.Add(ov);
                }
            }

            if (pruned.Count > 0)
            {
                resolvedProfiles.Add(new ApplicationButtonProfile
                {
                    ExecutablePath = execPath,
                    PackageFamilyName = pfn,
                    Overrides = pruned
                });
            }
        }

        var finalGlobalList = supportedButtons.Select(b => globalByButton[b]).ToList();
        int changedCount = CountChangedBindings(targetDevice, finalGlobalList, resolvedProfiles, supportedButtons);

        return new MappingImportPlan
        {
            GlobalMappings = finalGlobalList,
            ApplicationProfiles = resolvedProfiles,
            NewCustomApplications = newCustomApps,
            ScopeCount = 1 + resolvedProfiles.Count,
            AppScopeCount = resolvedProfiles.Count,
            ChangedBindingCount = changedCount
        };
    }

    public static void ApplyImport(ConfigService config, RemoteDevice targetDevice, MappingImportPlan plan)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(targetDevice);
        ArgumentNullException.ThrowIfNull(plan);

        if (config.IsReadOnlyDueToFutureVersion || config.IsReadBlocked)
        {
            throw new BackupErrorException(BackupErrorCode.Save);
        }

        var oldMappings = (targetDevice.Mappings ?? []).Select(m => m.Clone()).ToList();
        var oldProfiles = (targetDevice.ApplicationButtonProfiles ?? []).Select(p => p.Clone()).ToList();
        var oldCustomApps = (config.Current.CustomApplications ?? []).Select(a => a.Clone()).ToList();

        config.Update(cfg =>
        {
            var device = cfg.Devices.FirstOrDefault(d => string.Equals(d.Id, targetDevice.Id, StringComparison.OrdinalIgnoreCase))
                ?? targetDevice;

            foreach (var addedApp in plan.NewCustomApplications)
            {
                if (!cfg.CustomApplications.Any(a => string.Equals(a.Id, addedApp.Id, StringComparison.Ordinal)))
                {
                    cfg.CustomApplications.Add(addedApp.Clone());
                }
            }

            var supportedButtons = plan.GlobalMappings.Select(m => m.Button).ToHashSet();
            var preservedOtherButtons = (device.Mappings ?? [])
                .Where(m => !supportedButtons.Contains(m.Button))
                .Select(m => m.Clone());

            device.Mappings = preservedOtherButtons
                .Concat(plan.GlobalMappings.Select(m => m.Clone()))
                .ToList();
            device.ApplicationButtonProfiles = plan.ApplicationProfiles
                .Select(p => p.Clone())
                .ToList();
        }, save: true);

        if (config.HasSaveFailure)
        {
            // Roll back in-memory state if disk save failed.
            config.Update(cfg =>
            {
                var device = cfg.Devices.FirstOrDefault(d => string.Equals(d.Id, targetDevice.Id, StringComparison.OrdinalIgnoreCase))
                    ?? targetDevice;
                device.Mappings = oldMappings;
                device.ApplicationButtonProfiles = oldProfiles;
                cfg.CustomApplications = oldCustomApps;
            }, save: false);

            throw new BackupErrorException(BackupErrorCode.Save);
        }
    }

    private static bool TryBuildBindingBackup(
        string v1ButtonKey,
        RemoteButton button,
        ButtonTrigger trigger,
        ConfiguredButtonAction action,
        ConfiguredButtonAction singleClickAction,
        IReadOnlyDictionary<string, CustomApplicationProfile> customAppById,
        out MappingBindingBackup? exported)
    {
        exported = null;
        if (!Enum.IsDefined(action.Action) || action.Action == ButtonAction.ToggleVoice)
        {
            return false;
        }

        if (action.Action == ButtonAction.Disabled)
        {
            exported = new MappingBindingBackup
            {
                Button = v1ButtonKey,
                Trigger = ToTriggerWire(trigger),
                Action = nameof(ButtonAction.Disabled)
            };
            return true;
        }

        if (action.Action == ButtonAction.DirectPassthrough)
        {
            if (trigger != ButtonTrigger.SingleClick || !ButtonActionCatalog.SupportsDirectPassthrough(button))
                return false;

            exported = new MappingBindingBackup
            {
                Button = v1ButtonKey,
                Trigger = ToTriggerWire(trigger),
                Action = nameof(ButtonAction.DirectPassthrough),
                PassthroughUsage = action.PassthroughUsage != 0 ? action.PassthroughUsage : null
            };
            return true;
        }

        if (action.Action == ButtonAction.RepeatSingleClick)
        {
            if (trigger != ButtonTrigger.LongPress || !ButtonActionCatalog.CanRepeatOnHold(singleClickAction))
                return false;

            exported = new MappingBindingBackup
            {
                Button = v1ButtonKey,
                Trigger = ToTriggerWire(trigger),
                Action = nameof(ButtonAction.RepeatSingleClick)
            };
            return true;
        }

        if (action.Action == ButtonAction.CustomShortcut)
        {
            string? shortcut = NormalizeOptional(action.Shortcut);
            if (shortcut == null || !ShortcutKeyParser.IsValid(shortcut)) return false;

            exported = new MappingBindingBackup
            {
                Button = v1ButtonKey,
                Trigger = ToTriggerWire(trigger),
                Action = nameof(ButtonAction.CustomShortcut),
                Shortcut = shortcut,
                DeliveryMode = action.DeliveryMode == ShortcutDeliveryMode.UsbIpKeyboard
                    ? nameof(ShortcutDeliveryMode.UsbIpKeyboard)
                    : null
            };
            return true;
        }

        if (action.Action == ButtonAction.CustomShortcutSequence)
        {
            string? first = NormalizeOptional(action.Shortcut);
            string? second = NormalizeOptional(action.SecondaryShortcut);
            if (first == null || second == null ||
                !ShortcutKeyParser.IsValid(first) || !ShortcutKeyParser.IsValid(second))
            {
                return false;
            }

            exported = new MappingBindingBackup
            {
                Button = v1ButtonKey,
                Trigger = ToTriggerWire(trigger),
                Action = nameof(ButtonAction.CustomShortcutSequence),
                Shortcut = first,
                SecondaryShortcut = second,
                SecondaryShortcutDelayMs = ShortcutSequenceDelayPolicy.StoredValue(action.SecondaryShortcutDelayMs, ButtonAction.CustomShortcutSequence)
            };
            return true;
        }

        if (action.Action == ButtonAction.OpenUrl)
        {
            string? url = CustomActionUrlPolicy.NormalizedInput(action.Url);
            if (url == null || !CustomActionUrlPolicy.TryValidateUrl(url, out _)) return false;

            exported = new MappingBindingBackup
            {
                Button = v1ButtonKey,
                Trigger = ToTriggerWire(trigger),
                Action = nameof(ButtonAction.OpenUrl),
                Url = url
            };
            return true;
        }

        if (action.Action == ButtonAction.TextSnippet)
        {
            if (string.IsNullOrWhiteSpace(action.Text) || action.Text.Length > CommonPhrase.MaximumTextLength)
                return false;

            exported = new MappingBindingBackup
            {
                Button = v1ButtonKey,
                Trigger = ToTriggerWire(trigger),
                Action = nameof(ButtonAction.TextSnippet),
                Text = action.Text
            };
            return true;
        }

        if (action.Action == ButtonAction.OpenCustomApplication)
        {
            if (string.IsNullOrWhiteSpace(action.ApplicationProfileId) ||
                !customAppById.TryGetValue(action.ApplicationProfileId, out var profile))
            {
                return false;
            }

            string? aumid = NormalizeOptional(profile.ApplicationUserModelId);
            string? pfn = ExtractPfnFromAumid(aumid)
                ?? ApplicationButtonProfile.GetPackageFamilyNameFromPath(profile.ExecutablePath);
            string? exeName = ExtractFileName(profile.ExecutablePath);
            if (aumid == null && pfn == null && exeName == null) return false;

            string displayName = NormalizeOptional(profile.DisplayName)
                ?? (exeName != null ? Path.GetFileNameWithoutExtension(exeName) : pfn ?? aumid!);

            exported = new MappingBindingBackup
            {
                Button = v1ButtonKey,
                Trigger = ToTriggerWire(trigger),
                Action = nameof(ButtonAction.OpenCustomApplication),
                Arguments = aumid == null ? NormalizeOptional(action.Arguments) : null,
                LaunchApp = new PortableAppIdentity
                {
                    DisplayName = displayName,
                    PackageFamilyName = pfn,
                    ApplicationUserModelId = aumid,
                    ExecutableName = exeName
                }
            };
            return true;
        }

        exported = new MappingBindingBackup
        {
            Button = v1ButtonKey,
            Trigger = ToTriggerWire(trigger),
            Action = action.Action.ToString()
        };
        return true;
    }

    private static void ApplyScopeBindings(
        IReadOnlyList<MappingBindingBackup> bindings,
        HashSet<string> layoutSet,
        RemoteModelType modelType,
        IReadOnlyList<CustomApplicationProfile> existingApps,
        IReadOnlyList<InstalledAppDescriptor> installedApps,
        List<CustomApplicationProfile> newCustomApps,
        Action<RemoteButton, ButtonTrigger, ConfiguredButtonAction> assign)
    {
        var seenPairs = new HashSet<(RemoteButton, ButtonTrigger)>();
        foreach (var binding in bindings)
        {
            if (binding == null ||
                string.IsNullOrWhiteSpace(binding.Button) ||
                !layoutSet.Contains(binding.Button) ||
                !BackupButtonKeys.TryFromV1Key(binding.Button, out var button) ||
                !TryParseTriggerWire(binding.Trigger, out var trigger) ||
                !seenPairs.Add((button, trigger)))
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }

            if (RemoteDevice.IsSingleClickOnlyButton(modelType, button) && trigger != ButtonTrigger.SingleClick)
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }

            var configured = DecodeBindingAction(binding, button, trigger, existingApps, installedApps, newCustomApps);
            assign(button, trigger, configured);
        }
    }

    private static ConfiguredButtonAction DecodeBindingAction(
        MappingBindingBackup binding,
        RemoteButton button,
        ButtonTrigger trigger,
        IReadOnlyList<CustomApplicationProfile> existingApps,
        IReadOnlyList<InstalledAppDescriptor> installedApps,
        List<CustomApplicationProfile> newCustomApps)
    {
        if (string.IsNullOrWhiteSpace(binding.Action) ||
            !Enum.TryParse<ButtonAction>(binding.Action, ignoreCase: false, out var action) ||
            !Enum.IsDefined(action) ||
            action == ButtonAction.ToggleVoice)
        {
            throw new BackupErrorException(BackupErrorCode.InvalidContent);
        }

        switch (action)
        {
            case ButtonAction.Disabled:
                return ConfiguredButtonAction.Disabled;

            case ButtonAction.DirectPassthrough:
                if (trigger != ButtonTrigger.SingleClick || !ButtonActionCatalog.SupportsDirectPassthrough(button))
                    throw new BackupErrorException(BackupErrorCode.InvalidContent);
                return new ConfiguredButtonAction
                {
                    Action = ButtonAction.DirectPassthrough,
                    PassthroughUsage = binding.PassthroughUsage ?? 0
                };

            case ButtonAction.RepeatSingleClick:
                if (trigger != ButtonTrigger.LongPress)
                    throw new BackupErrorException(BackupErrorCode.InvalidContent);
                return new ConfiguredButtonAction { Action = ButtonAction.RepeatSingleClick };

            case ButtonAction.CustomShortcut:
                string? shortcut = NormalizeOptional(binding.Shortcut);
                if (shortcut == null || !ShortcutKeyParser.IsValid(shortcut))
                    throw new BackupErrorException(BackupErrorCode.InvalidContent);
                var deliveryMode = ShortcutDeliveryMode.Standard;
                if (!string.IsNullOrWhiteSpace(binding.DeliveryMode))
                {
                    if (!Enum.TryParse(binding.DeliveryMode, ignoreCase: false, out deliveryMode) ||
                        !Enum.IsDefined(deliveryMode))
                    {
                        throw new BackupErrorException(BackupErrorCode.InvalidContent);
                    }
                }
                return new ConfiguredButtonAction
                {
                    Action = ButtonAction.CustomShortcut,
                    Shortcut = shortcut,
                    DeliveryMode = deliveryMode
                };

            case ButtonAction.CustomShortcutSequence:
                string? first = NormalizeOptional(binding.Shortcut);
                string? second = NormalizeOptional(binding.SecondaryShortcut);
                if (first == null || second == null ||
                    !ShortcutKeyParser.IsValid(first) || !ShortcutKeyParser.IsValid(second))
                {
                    throw new BackupErrorException(BackupErrorCode.InvalidContent);
                }
                return new ConfiguredButtonAction
                {
                    Action = ButtonAction.CustomShortcutSequence,
                    Shortcut = first,
                    SecondaryShortcut = second,
                    SecondaryShortcutDelayMs = ShortcutSequenceDelayPolicy.StoredValue(
                        binding.SecondaryShortcutDelayMs,
                        ButtonAction.CustomShortcutSequence)
                };

            case ButtonAction.OpenUrl:
                string? url = CustomActionUrlPolicy.NormalizedInput(binding.Url);
                if (url == null || !CustomActionUrlPolicy.TryValidateUrl(url, out _))
                    throw new BackupErrorException(BackupErrorCode.InvalidContent);
                return new ConfiguredButtonAction
                {
                    Action = ButtonAction.OpenUrl,
                    Url = url
                };

            case ButtonAction.TextSnippet:
                if (string.IsNullOrWhiteSpace(binding.Text) || binding.Text.Length > CommonPhrase.MaximumTextLength)
                    throw new BackupErrorException(BackupErrorCode.InvalidContent);
                return new ConfiguredButtonAction
                {
                    Action = ButtonAction.TextSnippet,
                    Text = binding.Text
                };

            case ButtonAction.OpenCustomApplication:
                if (binding.LaunchApp == null)
                    throw new BackupErrorException(BackupErrorCode.InvalidContent);
                var profile = ResolveLaunchApp(binding.LaunchApp, existingApps, installedApps, newCustomApps);
                return new ConfiguredButtonAction
                {
                    Action = ButtonAction.OpenCustomApplication,
                    ApplicationProfileId = profile.Id,
                    Arguments = profile.ApplicationUserModelId == null ? NormalizeOptional(binding.Arguments) : null
                };

            default:
                return new ConfiguredButtonAction { Action = action };
        }
    }

    private static CustomApplicationProfile ResolveLaunchApp(
        PortableAppIdentity identity,
        IReadOnlyList<CustomApplicationProfile> existingApps,
        IReadOnlyList<InstalledAppDescriptor> installedApps,
        List<CustomApplicationProfile> newCustomApps)
    {
        string? aumid = NormalizeOptional(identity.ApplicationUserModelId);
        string? pfn = NormalizeOptional(identity.PackageFamilyName) ?? ExtractPfnFromAumid(aumid);
        string? exeName = NormalizeOptional(identity.ExecutableName);
        if (aumid == null && pfn == null && exeName == null)
        {
            throw new BackupErrorException(BackupErrorCode.InvalidContent);
        }

        string label = NormalizeOptional(identity.DisplayName) ?? exeName ?? pfn ?? aumid!;

        // 1. Check already-registered custom applications (including ones queued in this import).
        var allKnown = existingApps.Concat(newCustomApps);
        var matchedExisting = FindMatchingCustomApp(allKnown, aumid, pfn, exeName);
        if (matchedExisting != null) return matchedExisting;

        // 2. Resolve against locally installed applications.
        var matchedInstalled = FindMatchingInstalledApp(installedApps, aumid, pfn, exeName);
        if (matchedInstalled != null)
        {
            var created = new CustomApplicationProfile
            {
                Id = Guid.NewGuid().ToString("N"),
                DisplayName = NormalizeOptional(matchedInstalled.DisplayName) ?? label,
                ExecutablePath = matchedInstalled.ExecutablePath,
                ApplicationUserModelId = matchedInstalled.ApplicationUserModelId ?? aumid
            };
            newCustomApps.Add(created);
            return created;
        }

        throw new BackupErrorException(BackupErrorCode.UnresolvedApp, appName: label);
    }

    private static (string ExecutablePath, string? PackageFamilyName) ResolveAppScopeIdentity(
        MappingScopeBackup scope,
        IReadOnlyList<ApplicationButtonProfile>? existingProfiles,
        IReadOnlyList<InstalledAppDescriptor> installedApps)
    {
        string? pfn = NormalizeOptional(scope.PackageFamilyName);
        string? exeName = NormalizeOptional(scope.ExecutableName);
        if (pfn == null && exeName == null)
        {
            throw new BackupErrorException(BackupErrorCode.InvalidContent);
        }

        string label = NormalizeOptional(scope.DisplayName) ?? exeName ?? pfn ?? scope.Scope;

        // 1. Match an existing profile on this remote.
        if (existingProfiles != null)
        {
            foreach (var profile in existingProfiles)
            {
                if (pfn != null && string.Equals(profile.PackageFamilyName, pfn, StringComparison.OrdinalIgnoreCase))
                {
                    return (profile.ExecutablePath, pfn);
                }
                if (exeName != null && string.Equals(ExtractFileName(profile.ExecutablePath), exeName, StringComparison.OrdinalIgnoreCase))
                {
                    return (profile.ExecutablePath, profile.PackageFamilyName ?? pfn);
                }
            }
        }

        // 2. Match against locally installed apps.
        var matchedInstalled = FindMatchingInstalledApp(installedApps, null, pfn, exeName);
        if (matchedInstalled != null)
        {
            return (matchedInstalled.ExecutablePath, matchedInstalled.PackageFamilyName ?? pfn);
        }

        // 3. Packaged apps with a PFN can still match foreground windows reliably by PFN alone.
        if (pfn != null)
        {
            return (exeName ?? string.Empty, pfn);
        }

        throw new BackupErrorException(BackupErrorCode.UnresolvedApp, appName: label);
    }

    private static CustomApplicationProfile? FindMatchingCustomApp(
        IEnumerable<CustomApplicationProfile> candidates,
        string? aumid,
        string? pfn,
        string? exeName)
    {
        if (aumid != null)
        {
            var byAumid = candidates.FirstOrDefault(a =>
                string.Equals(a.ApplicationUserModelId, aumid, StringComparison.OrdinalIgnoreCase));
            if (byAumid != null) return byAumid;
        }

        if (pfn != null)
        {
            var byPfn = candidates.FirstOrDefault(a =>
                string.Equals(ExtractPfnFromAumid(a.ApplicationUserModelId) ?? ApplicationButtonProfile.GetPackageFamilyNameFromPath(a.ExecutablePath),
                    pfn, StringComparison.OrdinalIgnoreCase));
            if (byPfn != null) return byPfn;
        }

        if (exeName != null)
        {
            var byExe = candidates.FirstOrDefault(a =>
                string.Equals(ExtractFileName(a.ExecutablePath), exeName, StringComparison.OrdinalIgnoreCase));
            if (byExe != null) return byExe;
        }

        return null;
    }

    private static InstalledAppDescriptor? FindMatchingInstalledApp(
        IReadOnlyList<InstalledAppDescriptor> installed,
        string? aumid,
        string? pfn,
        string? exeName)
    {
        if (aumid != null)
        {
            var byAumid = installed.FirstOrDefault(a =>
                string.Equals(a.ApplicationUserModelId, aumid, StringComparison.OrdinalIgnoreCase));
            if (byAumid != null) return byAumid;
        }

        if (pfn != null)
        {
            var byPfn = installed.FirstOrDefault(a =>
                string.Equals(a.PackageFamilyName, pfn, StringComparison.OrdinalIgnoreCase));
            if (byPfn != null) return byPfn;
        }

        if (exeName != null)
        {
            var byExe = installed.FirstOrDefault(a =>
                string.Equals(ExtractFileName(a.ExecutablePath), exeName, StringComparison.OrdinalIgnoreCase));
            if (byExe != null) return byExe;
        }

        return null;
    }

    private static int CountChangedBindings(
        RemoteDevice currentDevice,
        IReadOnlyList<ButtonMapping> incomingGlobal,
        IReadOnlyList<ApplicationButtonProfile> incomingProfiles,
        IReadOnlyList<RemoteButton> supportedButtons)
    {
        int changed = 0;
        var currentGlobal = (currentDevice.Mappings ?? []).ToDictionary(m => m.Button);
        var incomingByButton = incomingGlobal.ToDictionary(m => m.Button);

        foreach (var button in supportedButtons)
        {
            var oldMap = currentGlobal.TryGetValue(button, out var om) ? om : new ButtonMapping { Button = button };
            var newMap = incomingByButton.TryGetValue(button, out var nm) ? nm : new ButtonMapping { Button = button };
            foreach (var trigger in AllTriggers)
            {
                if (!oldMap.GetConfiguredAction(trigger).Equals(newMap.GetConfiguredAction(trigger)))
                {
                    changed++;
                }
            }
        }

        // Count per-app scope diffs.
        static string ProfileKey(ApplicationButtonProfile p) =>
            !string.IsNullOrWhiteSpace(p.PackageFamilyName)
                ? "pfn:" + p.PackageFamilyName.ToLowerInvariant()
                : "path:" + (p.ExecutablePath ?? string.Empty).ToLowerInvariant();

        var oldProfilesByKey = (currentDevice.ApplicationButtonProfiles ?? [])
            .GroupBy(ProfileKey)
            .ToDictionary(g => g.Key, g => g.First());
        var newProfilesByKey = incomingProfiles
            .GroupBy(ProfileKey)
            .ToDictionary(g => g.Key, g => g.First());

        var allKeys = oldProfilesByKey.Keys.Union(newProfilesByKey.Keys);
        foreach (string key in allKeys)
        {
            oldProfilesByKey.TryGetValue(key, out var oldProfile);
            newProfilesByKey.TryGetValue(key, out var newProfile);

            foreach (var button in supportedButtons)
            {
                var oldOv = oldProfile?.Overrides.FirstOrDefault(o => o.Button == button);
                var newOv = newProfile?.Overrides.FirstOrDefault(o => o.Button == button);
                if (oldOv == null && newOv == null) continue;

                foreach (var trigger in AllTriggers)
                {
                    var oldAct = GetNullableTrigger(oldOv, trigger);
                    var newAct = GetNullableTrigger(newOv, trigger);
                    if (!Equals(oldAct, newAct))
                    {
                        changed++;
                    }
                }
            }
        }

        return changed;
    }

    private static ConfiguredButtonAction? GetNullableTrigger(ButtonMapping? mapping, ButtonTrigger trigger) => trigger switch
    {
        ButtonTrigger.SingleClick => mapping?.SingleClick,
        ButtonTrigger.DoubleClick => mapping?.DoubleClick,
        ButtonTrigger.LongPress => mapping?.LongPress,
        _ => null
    };

    private static string ToTriggerWire(ButtonTrigger trigger) => trigger switch
    {
        ButtonTrigger.SingleClick => "singleClick",
        ButtonTrigger.DoubleClick => "doubleClick",
        ButtonTrigger.LongPress => "longPress",
        _ => throw new ArgumentOutOfRangeException(nameof(trigger))
    };

    private static bool TryParseTriggerWire(string? value, out ButtonTrigger trigger)
    {
        switch (value)
        {
            case "singleClick":
                trigger = ButtonTrigger.SingleClick;
                return true;
            case "doubleClick":
                trigger = ButtonTrigger.DoubleClick;
                return true;
            case "longPress":
                trigger = ButtonTrigger.LongPress;
                return true;
            default:
                trigger = default;
                return false;
        }
    }

    private static int CompareBindings(MappingBindingBackup left, MappingBindingBackup right)
    {
        int cmp = string.Compare(left.Button, right.Button, StringComparison.Ordinal);
        if (cmp != 0) return cmp;
        return TriggerOrder(left.Trigger).CompareTo(TriggerOrder(right.Trigger));
    }

    private static int TriggerOrder(string trigger) => trigger switch
    {
        "singleClick" => 0,
        "doubleClick" => 1,
        "longPress" => 2,
        _ => 3
    };

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? ExtractFileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string trimmed = path.Trim();
        int slash = trimmed.LastIndexOfAny(['\\', '/']);
        string name = slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    private static string? ExtractPfnFromAumid(string? aumid)
    {
        if (string.IsNullOrWhiteSpace(aumid)) return null;
        int bang = aumid.IndexOf('!');
        return bang > 0 ? aumid[..bang].Trim() : null;
    }
}
