// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;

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

    [JsonPropertyName("voiceModeIndex")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? VoiceModeIndex { get; set; }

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

    /// <summary>
    /// Shortcut wheel slot actions (eight outer ring slots plus center OK). Only present
    /// on the global ("*") scope in mappings backup v2; application scopes must not carry a wheel.
    /// </summary>
    [JsonPropertyName("wheel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<MappingBindingBackup>? Wheel { get; set; }
}

public sealed record OmittedMappingBinding(
    string ScopeId,
    string ScopeLabel,
    RemoteButton Button,
    ButtonTrigger Trigger,
    ButtonAction Action,
    bool DowngradedToDisabled = false)
{
    public string DiagnosticToken => $"{ScopeId}/{Button}/{Trigger}/{Action}";
}

public sealed record MappingScopeDescriptor(
    string ScopeId,
    string DisplayName,
    bool IsGlobal,
    int BindingCount,
    bool ExistsOnTarget);

public sealed record MappingDiffItem(
    string ScopeLabel,
    string ButtonLabel,
    string TriggerLabel,
    string OldSummary,
    string NewSummary)
{
    public string SummaryLine => $"[{ScopeLabel}] {ButtonLabel} · {TriggerLabel}: {OldSummary} → {NewSummary}";
}

public sealed class MappingExportResult
{
    public byte[] Data { get; init; } = [];
    public IReadOnlyList<OmittedMappingBinding> OmittedBindings { get; init; } = [];
    public int ScopeCount { get; init; }
    public int BindingCount { get; init; }
}

public sealed class MappingImportPlan
{
    public bool ReplaceGlobal { get; init; }
    public List<ButtonMapping> GlobalMappings { get; init; } = [];
    /// <summary>
    /// Incoming shortcut wheel overrides when <see cref="ReplaceGlobal"/> is set;
    /// null means the wheel matches defaults (no overrides).
    /// </summary>
    public Dictionary<string, ConfiguredButtonAction>? WheelOverrides { get; init; }
    public List<ApplicationButtonProfile> SelectedApplicationProfiles { get; init; } = [];
    public List<CustomApplicationProfile> NewCustomApplications { get; init; } = [];
    public int ScopeCount { get; init; }
    public int ReplacedScopeCount { get; init; }
    public int CreatedScopeCount { get; init; }
    public int AppScopeCount { get; init; }
    public int ChangedBindingCount { get; init; }
    public IReadOnlyList<MappingDiffItem> DiffItems { get; init; } = [];
    public string ExpectedStateFingerprint { get; init; } = string.Empty;
}

public static class MappingBackupCodec
{
    private static readonly ButtonTrigger[] AllTriggers =
    [
        ButtonTrigger.SingleClick,
        ButtonTrigger.DoubleClick,
        ButtonTrigger.LongPress
    ];

    public static IReadOnlyList<MappingScopeDescriptor> InspectExportScopes(
        RemoteDevice device,
        IReadOnlyList<CustomApplicationProfile>? customApplications)
    {
        ArgumentNullException.ThrowIfNull(device);
        var (scopes, _) = BuildExportScopes(device, customApplications);
        string globalLabel = AppLocalization.Get("Mapping_AppScope_All");
        string globalExportLabel = globalLabel + " · " + AppLocalization.Get("Wheel_Title");
        return scopes.Select(s => new MappingScopeDescriptor(
            s.Scope,
            string.Equals(s.Scope, MappingScopeBackup.GlobalScopeId, StringComparison.Ordinal)
                ? globalExportLabel
                : (s.DisplayName ?? s.ExecutableName ?? s.Scope),
            string.Equals(s.Scope, MappingScopeBackup.GlobalScopeId, StringComparison.Ordinal),
            s.Bindings.Count + (string.Equals(s.Scope, MappingScopeBackup.GlobalScopeId, StringComparison.Ordinal) ? s.Wheel?.Count ?? 0 : 0),
            ExistsOnTarget: true)).ToArray();
    }

    public static IReadOnlyList<MappingScopeDescriptor> InspectImportScopes(
        RemoteDevice targetDevice,
        SettingsBackupEnvelope backup)
    {
        ArgumentNullException.ThrowIfNull(targetDevice);
        ArgumentNullException.ThrowIfNull(backup);
        if (backup.Scopes is not { Count: > 0 } scopes)
        {
            throw new BackupErrorException(BackupErrorCode.InvalidContent);
        }

        string globalLabel = AppLocalization.Get("Mapping_AppScope_All");
        string globalExportLabel = globalLabel + " · " + AppLocalization.Get("Wheel_Title");
        var list = new List<MappingScopeDescriptor>(scopes.Count);
        foreach (var scope in scopes)
        {
            if (scope == null || string.IsNullOrWhiteSpace(scope.Scope) || scope.Bindings == null)
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }

            string id = scope.Scope.Trim();
            bool isGlobal = string.Equals(id, MappingScopeBackup.GlobalScopeId, StringComparison.Ordinal);
            bool exists = isGlobal || FindExistingAppProfile(targetDevice.ApplicationButtonProfiles, scope) != null;
            string name = isGlobal
                ? globalExportLabel
                : (NormalizeOptional(scope.DisplayName) ?? NormalizeOptional(scope.ExecutableName) ?? id);
            list.Add(new MappingScopeDescriptor(id, name, isGlobal, scope.Bindings.Count + (isGlobal ? scope.Wheel?.Count ?? 0 : 0), exists));
        }

        return list;
    }

    public static MappingExportResult Export(
        RemoteDevice device,
        IReadOnlyList<CustomApplicationProfile>? customApplications,
        IReadOnlySet<string>? selectedScopeIds = null,
        string? operationId = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        string opId = operationId ?? BackupDiagnostics.NewOperationId();
        if (device.ModelType == RemoteModelType.Unknown)
        {
            BackupDiagnostics.Log(opId, BackupKind.Mappings, "export", device.ModelType, "encode", "failed", reason: BackupErrorCode.LayoutMismatch.ToLogReason());
            throw new BackupErrorException(BackupErrorCode.LayoutMismatch);
        }
        var (allScopes, allOmitted) = BuildExportScopes(device, customApplications);
        var layout = BackupButtonKeys.GetMappingLayout(device.ModelType);

        List<MappingScopeBackup> includedScopes;
        List<OmittedMappingBinding> includedOmitted;

        if (selectedScopeIds != null)
        {
            if (selectedScopeIds.Count == 0)
            {
                throw new BackupErrorException(BackupErrorCode.EmptySelection);
            }
            var selectedSet = new HashSet<string>(selectedScopeIds, StringComparer.OrdinalIgnoreCase);
            includedScopes = allScopes.Where(s => selectedSet.Contains(s.Scope)).ToList();
            if (includedScopes.Count == 0)
            {
                throw new BackupErrorException(BackupErrorCode.EmptySelection);
            }
            includedOmitted = allOmitted.Where(o => selectedSet.Contains(o.ScopeId)).ToList();
        }
        else
        {
            includedScopes = allScopes;
            includedOmitted = allOmitted;
        }

        int totalBindings = includedScopes.Sum(s => s.Bindings.Count + (s.Wheel?.Count ?? 0));
        var envelope = new SettingsBackupEnvelope
        {
            Version = SettingsBackupConstants.VersionFor(BackupKind.Mappings),
            Kind = BackupKind.Mappings.ToWireValue(),
            Platform = SettingsBackupConstants.PlatformWindows,
            Model = RemoteBackupModel.ToBackupModelId(device.ModelType),
            Layout = layout.ToList(),
            Scopes = includedScopes,
            Website = SettingsBackupConstants.ExportWebsite,
            Github = SettingsBackupConstants.ExportGithub
        };

        byte[] data = SettingsBackupCodec.SerializeEnvelope(envelope);
        if (data.Length > SettingsBackupConstants.ByteLimit)
        {
            BackupDiagnostics.Log(opId, BackupKind.Mappings, "export", device.ModelType, "encode", "failed", bytes: data.Length, reason: BackupErrorCode.TooLarge.ToLogReason());
            throw new BackupErrorException(BackupErrorCode.TooLarge);
        }

        BackupDiagnostics.Log(
            opId,
            BackupKind.Mappings,
            "export",
            device.ModelType,
            "encode",
            "ok",
            bytes: data.Length,
            scopes: includedScopes.Count,
            omitted: includedOmitted.Count,
            omittedDetails: includedOmitted.Select(o => o.DiagnosticToken).ToArray());

        return new MappingExportResult
        {
            Data = data,
            OmittedBindings = includedOmitted,
            ScopeCount = includedScopes.Count,
            BindingCount = totalBindings
        };
    }

    public static string ComputeStateFingerprint(
        RemoteDevice targetDevice,
        IReadOnlyList<CustomApplicationProfile>? customApplications)
    {
        ArgumentNullException.ThrowIfNull(targetDevice);
        var snapshot = new
        {
            targetDevice.Id,
            targetDevice.ModelType,
            Mappings = targetDevice.Mappings ?? [],
            WheelOverrides = targetDevice.WheelOverrides,
            ApplicationButtonProfiles = targetDevice.ApplicationButtonProfiles ?? [],
            CustomApplications = customApplications ?? []
        };
        return JsonSerializer.Serialize(snapshot, SettingsBackupCodec.SerializerOptions);
    }

    public static string ComputeStateFingerprint(ConfigService config, RemoteDevice targetDevice)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(targetDevice);
        var liveDevice = config.Current.Devices.FirstOrDefault(d =>
            string.Equals(d.Id, targetDevice.Id, StringComparison.OrdinalIgnoreCase));
        if (liveDevice == null)
        {
            return "MISSING:" + targetDevice.Id;
        }
        return ComputeStateFingerprint(liveDevice, config.Current.CustomApplications);
    }

    public static MappingImportPlan PlanImport(
        RemoteDevice targetDevice,
        IReadOnlyList<CustomApplicationProfile>? existingCustomApplications,
        SettingsBackupEnvelope backup,
        IReadOnlyList<InstalledAppDescriptor>? installedApplications,
        IReadOnlySet<string>? selectedScopeIds = null)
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
        string fingerprint = ComputeStateFingerprint(targetDevice, existingApps);

        var seenScopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validScopes = new List<MappingScopeBackup>();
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
            validScopes.Add(scope);
        }

        List<MappingScopeBackup> selectedScopes;
        if (selectedScopeIds != null)
        {
            if (selectedScopeIds.Count == 0)
            {
                throw new BackupErrorException(BackupErrorCode.EmptySelection);
            }
            var selectedSet = new HashSet<string>(selectedScopeIds, StringComparer.OrdinalIgnoreCase);
            selectedScopes = validScopes.Where(s => selectedSet.Contains(s.Scope.Trim())).ToList();
            if (selectedScopes.Count != selectedSet.Count)
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }
        }
        else
        {
            selectedScopes = validScopes;
        }

        MappingScopeBackup? globalScope = selectedScopes.FirstOrDefault(s =>
            string.Equals(s.Scope.Trim(), MappingScopeBackup.GlobalScopeId, StringComparison.Ordinal));
        var appScopes = selectedScopes.Where(s =>
            !string.Equals(s.Scope.Trim(), MappingScopeBackup.GlobalScopeId, StringComparison.Ordinal)).ToList();

        var supportedButtons = BackupButtonKeys.GetMappingButtons(targetDevice.ModelType);
        var currentGlobalByButton = (targetDevice.Mappings ?? []).ToDictionary(m => m.Button);
        var effectiveGlobalByButton = supportedButtons.ToDictionary(
            b => b,
            b => currentGlobalByButton.TryGetValue(b, out var existing)
                ? existing.Clone()
                : new ButtonMapping
                {
                    Button = b,
                    SingleClick = ConfiguredButtonAction.Disabled,
                    DoubleClick = ConfiguredButtonAction.Disabled,
                    LongPress = ConfiguredButtonAction.Disabled
                });

        bool replaceGlobal = globalScope != null;
        Dictionary<string, ConfiguredButtonAction>? incomingWheelOverrides = null;
        int replacedScopes = 0;
        int createdScopes = 0;
        var diffItems = new List<MappingDiffItem>();
        string globalLabel = AppLocalization.Get("Mapping_AppScope_All");

        if (globalScope != null)
        {
            replacedScopes++;

            // Global scope must explicitly cover SingleClick for every layout button so
            // missing buttons are never silently wiped to Disabled.
            var singleButtons = new HashSet<string>(
                globalScope.Bindings
                    .Where(b => b != null && string.Equals(b.Trigger, "singleClick", StringComparison.Ordinal))
                    .Select(b => b.Button),
                StringComparer.Ordinal);
            if (!singleButtons.SetEquals(layoutSet))
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }

            var incomingGlobal = supportedButtons.ToDictionary(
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
                    incomingGlobal[button].SetConfiguredAction(trigger, configured);
                });

            foreach (var mapping in incomingGlobal.Values)
            {
                var single = mapping.GetConfiguredAction(ButtonTrigger.SingleClick);
                var longPress = mapping.GetConfiguredAction(ButtonTrigger.LongPress);
                if (longPress.Action == ButtonAction.RepeatSingleClick && !ButtonActionCatalog.CanRepeatOnHold(single))
                {
                    throw new BackupErrorException(BackupErrorCode.InvalidContent);
                }
            }

            // Shortcut wheel: global scope must carry one single-click entry per slot.
            var wheelButtons = ShortcutWheel.Buttons(targetDevice.ModelType);
            var wheelDefaults = ShortcutWheel.Defaults(targetDevice.ModelType);
            if (globalScope.Wheel == null || globalScope.Wheel.Count != wheelButtons.Count)
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }
            var expectedWheelKeys = new Dictionary<string, RemoteButton>(StringComparer.Ordinal);
            foreach (var wheelButton in wheelButtons)
            {
                string? wheelKey = BackupButtonKeys.ToV1Key(wheelButton);
                if (wheelKey == null) throw new BackupErrorException(BackupErrorCode.InvalidContent);
                expectedWheelKeys[wheelKey] = wheelButton;
            }
            var seenWheelKeys = new HashSet<string>(StringComparer.Ordinal);
            var effectiveWheel = wheelDefaults.ToDictionary(pair => pair.Key, pair => pair.Value.Clone());
            var wheelOverrides = new Dictionary<string, ConfiguredButtonAction>(StringComparer.Ordinal);
            foreach (var entry in globalScope.Wheel)
            {
                if (entry == null ||
                    string.IsNullOrWhiteSpace(entry.Button) ||
                    !expectedWheelKeys.TryGetValue(entry.Button, out var wheelButton) ||
                    !seenWheelKeys.Add(entry.Button))
                {
                    throw new BackupErrorException(BackupErrorCode.InvalidContent);
                }
                if (!TryParseTriggerWire(entry.Trigger, out var wheelTrigger) || wheelTrigger != ButtonTrigger.SingleClick)
                {
                    throw new BackupErrorException(BackupErrorCode.InvalidContent);
                }
                var configured = DecodeBindingAction(
                    entry, wheelButton, ButtonTrigger.SingleClick, existingApps, installed, newCustomApps);
                configured.Normalize();
                if (!ShortcutWheel.Allows(configured.Action))
                {
                    throw new BackupErrorException(BackupErrorCode.InvalidContent);
                }
                effectiveWheel[wheelButton] = configured;
                if (!configured.Equals(wheelDefaults[wheelButton]))
                {
                    wheelOverrides[wheelButton.ToString()] = configured;
                }
            }

            var allAppsForSummary = existingApps.Concat(newCustomApps).ToList();
            foreach (var button in supportedButtons)
            {
                var oldMap = effectiveGlobalByButton[button];
                var newMap = incomingGlobal[button];
                foreach (var trigger in AllTriggers)
                {
                    var oldAct = oldMap.GetConfiguredAction(trigger);
                    var newAct = newMap.GetConfiguredAction(trigger);
                    if (!oldAct.Equals(newAct))
                    {
                        diffItems.Add(new MappingDiffItem(
                            globalLabel,
                            RemoteButtonMetadata.GetDisplayName(button),
                            TriggerDisplayName(trigger),
                            FormatActionSummary(oldAct, allAppsForSummary),
                            FormatActionSummary(newAct, allAppsForSummary)));
                    }
                }
            }

            effectiveGlobalByButton = incomingGlobal;

            string wheelLabel = AppLocalization.Get("Wheel_Title");
            foreach (var wheelButton in wheelButtons)
            {
                var oldWheel = targetDevice.GetWheelAction(wheelButton);
                var newWheel = effectiveWheel[wheelButton];
                if (!oldWheel.Equals(newWheel))
                {
                    diffItems.Add(new MappingDiffItem(
                        globalLabel,
                        wheelLabel + " · " + RemoteButtonMetadata.GetDisplayName(wheelButton),
                        TriggerDisplayName(ButtonTrigger.SingleClick),
                        FormatActionSummary(oldWheel, allAppsForSummary),
                        FormatActionSummary(newWheel, allAppsForSummary)));
                }
            }
            incomingWheelOverrides = wheelOverrides.Count == 0 ? null : wheelOverrides;
        }

        // Build per-app override profiles for selected app scopes.
        var resolvedProfiles = new List<ApplicationButtonProfile>();
        var allAppsSnapshot = existingApps.Concat(newCustomApps).ToList();

        foreach (var appScope in appScopes)
        {
            if (appScope.Wheel != null)
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }
            var existingProfile = FindExistingAppProfile(targetDevice.ApplicationButtonProfiles, appScope);
            if (existingProfile != null) replacedScopes++;
            else createdScopes++;

            var (execPath, pfn) = ResolveAppScopeIdentity(appScope, targetDevice.ApplicationButtonProfiles, installed);
            string scopeLabel = NormalizeOptional(appScope.DisplayName) ?? NormalizeOptional(appScope.ExecutableName) ?? appScope.Scope;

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

            // Prune overrides that match effective global scope.
            var pruned = new List<ButtonMapping>();
            foreach (var ov in overridesByButton.Values)
            {
                var inherited = effectiveGlobalByButton[ov.Button];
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

            var newProfile = new ApplicationButtonProfile
            {
                Preset = existingProfile?.Preset,
                ExecutablePath = execPath,
                PackageFamilyName = pfn,
                Overrides = pruned
            };
            resolvedProfiles.Add(newProfile);

            // Compute per-binding diff against existing profile (if any).
            allAppsSnapshot = existingApps.Concat(newCustomApps).ToList();
            string inheritText = AppLocalization.Get("Mapping_Inherited");
            foreach (var button in supportedButtons)
            {
                var oldOv = existingProfile?.Overrides.FirstOrDefault(o => o.Button == button);
                var newOv = pruned.FirstOrDefault(o => o.Button == button);
                if (oldOv == null && newOv == null) continue;

                foreach (var trigger in AllTriggers)
                {
                    var oldAct = GetNullableTrigger(oldOv, trigger);
                    var newAct = GetNullableTrigger(newOv, trigger);
                    if (!Equals(oldAct, newAct))
                    {
                        diffItems.Add(new MappingDiffItem(
                            scopeLabel,
                            RemoteButtonMetadata.GetDisplayName(button),
                            TriggerDisplayName(trigger),
                            oldAct == null ? inheritText : FormatActionSummary(oldAct, allAppsSnapshot),
                            newAct == null ? inheritText : FormatActionSummary(newAct, allAppsSnapshot)));
                    }
                }
            }
        }

        var finalGlobalList = replaceGlobal
            ? supportedButtons.Select(b => effectiveGlobalByButton[b]).ToList()
            : [];

        return new MappingImportPlan
        {
            ReplaceGlobal = replaceGlobal,
            GlobalMappings = finalGlobalList,
            WheelOverrides = replaceGlobal ? incomingWheelOverrides : null,
            SelectedApplicationProfiles = resolvedProfiles,
            NewCustomApplications = newCustomApps,
            ScopeCount = (replaceGlobal ? 1 : 0) + resolvedProfiles.Count,
            ReplacedScopeCount = replacedScopes,
            CreatedScopeCount = createdScopes,
            AppScopeCount = resolvedProfiles.Count,
            ChangedBindingCount = diffItems.Count,
            DiffItems = diffItems,
            ExpectedStateFingerprint = fingerprint
        };
    }

    public static void ApplyImport(
        ConfigService config,
        RemoteDevice targetDevice,
        MappingImportPlan plan,
        string? operationId = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(targetDevice);
        ArgumentNullException.ThrowIfNull(plan);

        string opId = operationId ?? BackupDiagnostics.NewOperationId();
        if (config.IsReadOnlyDueToFutureVersion || config.IsReadBlocked)
        {
            BackupDiagnostics.Log(opId, BackupKind.Mappings, "import", targetDevice.ModelType, "apply", "failed", reason: "save_failed");
            throw new BackupErrorException(BackupErrorCode.Save);
        }

        // Verify nothing changed on the target remote or custom apps since preview.
        if (!string.IsNullOrEmpty(plan.ExpectedStateFingerprint))
        {
            string liveFingerprint = ComputeStateFingerprint(config, targetDevice);
            if (!string.Equals(liveFingerprint, plan.ExpectedStateFingerprint, StringComparison.Ordinal))
            {
                BackupDiagnostics.Log(opId, BackupKind.Mappings, "import", targetDevice.ModelType, "apply", "failed", reason: "stale");
                throw new BackupErrorException(BackupErrorCode.Stale);
            }
        }

        var liveDevice = config.Current.Devices.FirstOrDefault(d =>
            string.Equals(d.Id, targetDevice.Id, StringComparison.OrdinalIgnoreCase)) ?? targetDevice;

        var oldMappings = (liveDevice.Mappings ?? []).Select(m => m.Clone()).ToList();
        var oldProfiles = (liveDevice.ApplicationButtonProfiles ?? []).Select(p => p.Clone()).ToList();
        var oldCustomApps = (config.Current.CustomApplications ?? []).Select(a => a.Clone()).ToList();
        var oldWheelOverrides = liveDevice.WheelOverrides == null
            ? null
            : liveDevice.WheelOverrides.ToDictionary(
                pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal);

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

            if (plan.ReplaceGlobal)
            {
                var supportedButtons = plan.GlobalMappings.Select(m => m.Button).ToHashSet();
                var preservedOtherButtons = (device.Mappings ?? [])
                    .Where(m => !supportedButtons.Contains(m.Button))
                    .Select(m => m.Clone());

                device.Mappings = preservedOtherButtons
                    .Concat(plan.GlobalMappings.Select(m => m.Clone()))
                    .ToList();
                device.WheelOverrides = plan.WheelOverrides == null
                    ? null
                    : plan.WheelOverrides.ToDictionary(
                        pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal);
            }

            if (plan.SelectedApplicationProfiles.Count > 0)
            {
                var mergedProfiles = (device.ApplicationButtonProfiles ?? []).Select(p => p.Clone()).ToList();
                foreach (var incomingProfile in plan.SelectedApplicationProfiles)
                {
                    int existingIdx = mergedProfiles.FindIndex(p => ProfilesMatchSameApp(p, incomingProfile));
                    if (incomingProfile.Overrides.Count == 0)
                    {
                        if (existingIdx >= 0) mergedProfiles.RemoveAt(existingIdx);
                    }
                    else if (existingIdx >= 0)
                    {
                        mergedProfiles[existingIdx] = incomingProfile.Clone();
                    }
                    else
                    {
                        mergedProfiles.Add(incomingProfile.Clone());
                    }
                }
                device.ApplicationButtonProfiles = mergedProfiles;
            }
        }, save: true);

        if (config.HasSaveFailure)
        {
            // Roll back in-memory state if disk save failed.
            config.Update(cfg =>
            {
                var device = cfg.Devices.FirstOrDefault(d => string.Equals(d.Id, targetDevice.Id, StringComparison.OrdinalIgnoreCase))
                    ?? targetDevice;
                device.Mappings = oldMappings;
                device.WheelOverrides = oldWheelOverrides;
                device.ApplicationButtonProfiles = oldProfiles;
                cfg.CustomApplications = oldCustomApps;
            }, save: false);

            BackupDiagnostics.Log(opId, BackupKind.Mappings, "import", targetDevice.ModelType, "apply", "failed", reason: "save_failed");
            throw new BackupErrorException(BackupErrorCode.Save);
        }

        BackupDiagnostics.Log(
            opId,
            BackupKind.Mappings,
            "import",
            targetDevice.ModelType,
            "apply",
            "ok",
            scopes: plan.ScopeCount);
    }

    private static (List<MappingScopeBackup> Scopes, List<OmittedMappingBinding> Omitted) BuildExportScopes(
        RemoteDevice device,
        IReadOnlyList<CustomApplicationProfile>? customApplications)
    {
        var customApps = customApplications ?? [];
        var customAppById = customApps.ToDictionary(a => a.Id, StringComparer.Ordinal);
        var supportedButtons = BackupButtonKeys.GetMappingButtons(device.ModelType);
        var deviceMappings = (device.Mappings ?? []).ToDictionary(m => m.Button);

        var scopes = new List<MappingScopeBackup>();
        var omitted = new List<OmittedMappingBinding>();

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
                    }
                }
                else
                {
                    bool downgraded = trigger == ButtonTrigger.SingleClick;
                    omitted.Add(new OmittedMappingBinding(
                        MappingScopeBackup.GlobalScopeId,
                        AppLocalization.Get("Mapping_AppScope_All"),
                        button,
                        trigger,
                        action.Action,
                        downgraded));
                    if (downgraded)
                    {
                        globalBindings.Add(new MappingBindingBackup
                        {
                            Button = v1Key,
                            Trigger = ToTriggerWire(trigger),
                            Action = nameof(ButtonAction.Disabled)
                        });
                    }
                }
            }
        }

        globalBindings.Sort(CompareBindings);

        var wheelBindings = new List<MappingBindingBackup>();
        foreach (var wheelButton in ShortcutWheel.Buttons(device.ModelType))
        {
            string? wheelKey = BackupButtonKeys.ToV1Key(wheelButton);
            if (wheelKey == null) continue;
            var wheelAction = device.GetWheelAction(wheelButton);
            if (TryBuildBindingBackup(
                    wheelKey, wheelButton, ButtonTrigger.SingleClick, wheelAction, wheelAction,
                    customAppById, out var exportedWheel) && exportedWheel != null)
            {
                wheelBindings.Add(exportedWheel);
            }
            else
            {
                omitted.Add(new OmittedMappingBinding(
                    MappingScopeBackup.GlobalScopeId,
                    AppLocalization.Get("Mapping_AppScope_All"),
                    wheelButton,
                    ButtonTrigger.SingleClick,
                    wheelAction.Action,
                    DowngradedToDisabled: true));
                wheelBindings.Add(new MappingBindingBackup
                {
                    Button = wheelKey,
                    Trigger = ToTriggerWire(ButtonTrigger.SingleClick),
                    Action = nameof(ButtonAction.Disabled)
                });
            }
        }

        scopes.Add(new MappingScopeBackup
        {
            Scope = MappingScopeBackup.GlobalScopeId,
            Bindings = globalBindings,
            Wheel = wheelBindings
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
                        }
                    }
                    else
                    {
                        omitted.Add(new OmittedMappingBinding(scopeId, displayName, ov.Button, trigger, overrideAction.Action));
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

        return (scopes, omitted);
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

        if (action.Action == ButtonAction.SelectVoiceMode)
        {
            if (action.VoiceModeIndex is not (>= 0 and < VoiceInputModes.Limit))
                return false;

            exported = new MappingBindingBackup
            {
                Button = v1ButtonKey,
                Trigger = ToTriggerWire(trigger),
                Action = nameof(ButtonAction.SelectVoiceMode),
                VoiceModeIndex = action.VoiceModeIndex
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
                Shortcut = shortcut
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

            case ButtonAction.SelectVoiceMode:
                if (binding.VoiceModeIndex is not (>= 0 and < VoiceInputModes.Limit))
                    throw new BackupErrorException(BackupErrorCode.InvalidContent);
                return new ConfiguredButtonAction { Action = action, VoiceModeIndex = binding.VoiceModeIndex };

            case ButtonAction.CustomShortcut:
                string? shortcut = NormalizeOptional(binding.Shortcut);
                if (shortcut == null || !ShortcutKeyParser.IsValid(shortcut))
                    throw new BackupErrorException(BackupErrorCode.InvalidContent);
                if (!string.IsNullOrWhiteSpace(binding.DeliveryMode) &&
                    (!Enum.TryParse<ShortcutDeliveryMode>(binding.DeliveryMode, ignoreCase: false, out var parsedMode) ||
                     !Enum.IsDefined(parsedMode)))
                {
                    throw new BackupErrorException(BackupErrorCode.InvalidContent);
                }
                return new ConfiguredButtonAction
                {
                    Action = ButtonAction.CustomShortcut,
                    Shortcut = shortcut,
                    DeliveryMode = ShortcutDeliveryMode.Standard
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

        var allKnown = existingApps.Concat(newCustomApps);
        var matchedExisting = FindMatchingCustomApp(allKnown, aumid, pfn, exeName);
        if (matchedExisting != null) return matchedExisting;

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

    private static ApplicationButtonProfile? FindExistingAppProfile(
        IReadOnlyList<ApplicationButtonProfile>? existingProfiles,
        MappingScopeBackup scope)
    {
        if (existingProfiles == null) return null;
        string? pfn = NormalizeOptional(scope.PackageFamilyName);
        string? exeName = NormalizeOptional(scope.ExecutableName);

        foreach (var profile in existingProfiles)
        {
            if (pfn != null && string.Equals(profile.PackageFamilyName, pfn, StringComparison.OrdinalIgnoreCase))
            {
                return profile;
            }
            if (exeName != null && string.Equals(ExtractFileName(profile.ExecutablePath), exeName, StringComparison.OrdinalIgnoreCase))
            {
                return profile;
            }
        }
        return null;
    }

    private static bool ProfilesMatchSameApp(ApplicationButtonProfile left, ApplicationButtonProfile right)
    {
        string? leftPfn = NormalizeOptional(left.PackageFamilyName);
        string? rightPfn = NormalizeOptional(right.PackageFamilyName);
        if (leftPfn != null && rightPfn != null)
        {
            return string.Equals(leftPfn, rightPfn, StringComparison.OrdinalIgnoreCase);
        }
        string? leftExe = ExtractFileName(left.ExecutablePath);
        string? rightExe = ExtractFileName(right.ExecutablePath);
        if (leftExe != null && rightExe != null)
        {
            return string.Equals(leftExe, rightExe, StringComparison.OrdinalIgnoreCase);
        }
        return string.Equals(left.ExecutablePath, right.ExecutablePath, StringComparison.OrdinalIgnoreCase);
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

        var existing = FindExistingAppProfile(existingProfiles, scope);
        if (existing != null)
        {
            return (existing.ExecutablePath, existing.PackageFamilyName ?? pfn);
        }

        var matchedInstalled = FindMatchingInstalledApp(installedApps, null, pfn, exeName);
        if (matchedInstalled != null)
        {
            return (matchedInstalled.ExecutablePath, matchedInstalled.PackageFamilyName ?? pfn);
        }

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

    private static string TriggerDisplayName(ButtonTrigger trigger) => trigger switch
    {
        ButtonTrigger.SingleClick => AppLocalization.Get("Trigger_Single"),
        ButtonTrigger.DoubleClick => AppLocalization.Get("Trigger_Double"),
        ButtonTrigger.LongPress => AppLocalization.Get("Trigger_Long"),
        _ => trigger.ToString()
    };

    private static string FormatActionSummary(
        ConfiguredButtonAction action,
        IReadOnlyList<CustomApplicationProfile> customApps) => action.Action switch
    {
        ButtonAction.Disabled => AppLocalization.Get("Action_Disabled"),
        ButtonAction.SelectVoiceMode when action.VoiceModeIndex is int index =>
            $"{AppLocalization.Get("VoiceMode_Target")} {index + 1}",
        ButtonAction.CustomShortcut => !string.IsNullOrWhiteSpace(action.Shortcut)
            ? action.Shortcut
            : AppLocalization.Get("Action_CustomShortcut"),
        ButtonAction.CustomShortcutSequence => !string.IsNullOrWhiteSpace(action.Shortcut) && !string.IsNullOrWhiteSpace(action.SecondaryShortcut)
            ? $"{action.Shortcut} → {action.SecondaryShortcut}"
            : AppLocalization.Get("Action_CustomShortcutSequence"),
        ButtonAction.OpenUrl => !string.IsNullOrWhiteSpace(action.Url)
            ? action.Url
            : AppLocalization.Get("Action_OpenUrl"),
        ButtonAction.TextSnippet => !string.IsNullOrWhiteSpace(action.Text)
            ? (action.Text.Length > 24 ? action.Text[..23] + "…" : action.Text)
            : AppLocalization.Get("Action_TextSnippet"),
        ButtonAction.OpenCustomApplication => customApps.FirstOrDefault(a =>
                string.Equals(a.Id, action.ApplicationProfileId, StringComparison.Ordinal))?.DisplayName
            ?? AppLocalization.Get("Action_OpenCustomApplication"),
        _ => ButtonActionCatalog.GetDisplayName(action.Action)
    };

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
