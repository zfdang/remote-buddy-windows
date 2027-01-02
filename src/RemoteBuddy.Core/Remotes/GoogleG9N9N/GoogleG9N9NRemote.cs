// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;

namespace RemoteBuddy.Core.Remotes.GoogleG9N9N;

public sealed class GoogleG9N9NRemote : RemoteDefinitionBase
{
    private static readonly string[] GuideSteps =
    [
        "Devices_Guide_G9N9N_1",
        "Devices_Guide_G9N9N_2"
    ];

    private static readonly RemoteCapabilities SharedGoogleCapabilities = new(
        SupportsSmartToggleVoiceMode: true,
        SuppressesAcSearchKey: false,
        DropsMultiKeyReleaseFrames: true,
        UsesPreparsedConsumerHid: true,
        RequiresPnpVersionReadBeforeVoice: true,
        SupportsAtvvMicExtendKeepalive: true,
        SuppressesBrowserHomeKey: true);

    private static readonly RemoteCommonPhraseLayout SharedLayout = new(
        SupportsBaseButtons: true,
        ExtraButtonRows:
        [
            [RemoteButton.Home, RemoteButton.Mute],
            [RemoteButton.YouTube, RemoteButton.Netflix],
            [RemoteButton.Power, RemoteButton.Input]
        ]);

    private static readonly RemoteMappingCanvasSpec CanvasSpec = new(
        CanvasHeight: 670,
        RemoteSize: new RemoteSizeSpec(156, 468),
        VoicePlacement: new RemoteVoicePlacementSpec(RemoteMappingSide.Right, new NormalizedPoint(0.71, 0.38), 0.445),
        ButtonPlacements:
        [
            new(RemoteButton.Up, RemoteMappingSide.Left, new NormalizedPoint(0.50, 0.072), 0.065),
            new(RemoteButton.Left, RemoteMappingSide.Left, new NormalizedPoint(0.15, 0.185), 0.19),
            new(RemoteButton.Ok, RemoteMappingSide.Left, new NormalizedPoint(0.50, 0.185), 0.315),
            new(RemoteButton.Down, RemoteMappingSide.Left, new NormalizedPoint(0.50, 0.295), 0.44),
            new(RemoteButton.Back, RemoteMappingSide.Left, new NormalizedPoint(0.27, 0.38), 0.565),
            new(RemoteButton.Home, RemoteMappingSide.Left, new NormalizedPoint(0.27, 0.505), 0.69),
            new(RemoteButton.YouTube, RemoteMappingSide.Left, new NormalizedPoint(0.27, 0.625), 0.815),
            new(RemoteButton.Power, RemoteMappingSide.Left, new NormalizedPoint(0.27, 0.74), 0.94),

            new(RemoteButton.Right, RemoteMappingSide.Right, new NormalizedPoint(0.83, 0.185), 0.065),
            new(RemoteButton.VolumeUp, RemoteMappingSide.Right, new NormalizedPoint(0.95, 0.25), 0.195),
            new(RemoteButton.VolumeDown, RemoteMappingSide.Right, new NormalizedPoint(0.95, 0.35), 0.32),
            new(RemoteButton.Mute, RemoteMappingSide.Right, new NormalizedPoint(0.71, 0.505), 0.57),
            new(RemoteButton.Netflix, RemoteMappingSide.Right, new NormalizedPoint(0.71, 0.625), 0.695),
            new(RemoteButton.Input, RemoteMappingSide.Right, new NormalizedPoint(0.71, 0.74), 0.82)
        ]);

    public override RemoteModelType ModelType => RemoteModelType.GoogleG9N9N;
    public override string IllustrationResourcePath => "/Resources/ChromecastG9N9NPhoto.png";
    public override string MappingDeviceNoteKey => "Mapping_DeviceNote_G9N9N";
    public override IReadOnlyList<ushort> VendorIds { get; } = [G9N9NProtocol.VendorId];
    public override IReadOnlyList<ushort> ProductIds { get; } = [G9N9NProtocol.ProductId];
    protected override string UsageGuideTitleKey => "Devices_Guide_G9N9N_Title";
    protected override IReadOnlyList<string> UsageGuideStepKeys => GuideSteps;
    protected override string HandsFreeGuideStepKey => "Devices_Guide_G9N9N_3";
    private static readonly Dictionary<RemoteButton, NativeKeyPolicy> NativePolicies =
        new Dictionary<RemoteButton, NativeKeyPolicy>
        {
            [RemoteButton.Home] = NativeKeyPolicy.For(NativeKeyBehavior.BrowserHome),
            [RemoteButton.Back] = NativeKeyPolicy.For(NativeKeyBehavior.BrowserBack),
            [RemoteButton.Mute] = NativeKeyPolicy.For(NativeKeyBehavior.Mute),
            [RemoteButton.VolumeUp] = NativeKeyPolicy.For(NativeKeyBehavior.VolumeUp),
            [RemoteButton.VolumeDown] = NativeKeyPolicy.For(NativeKeyBehavior.VolumeDown),
        };

    public override RemoteCapabilities Capabilities => SharedGoogleCapabilities;
    public override RemoteMappingCanvasSpec MappingCanvas => CanvasSpec;
    public override RemoteCommonPhraseLayout CommonPhraseLayout => SharedLayout;
    public override IReadOnlyDictionary<RemoteButton, NativeKeyPolicy> NativeKeys => NativePolicies;

    public override string GetDisplayName() => "Chromecast Voice Remote (G9N9N)";

    public override bool MatchesBluetoothName(string? name) =>
        G9N9NProtocol.IsCandidate(name) && !G9N9NProtocol.IsGoogleStreamerCandidate(name);

    public override bool MatchesPnpId(ushort vendorId, ushort productId) =>
        G9N9NProtocol.IdentifyModelFromPnp(vendorId, productId) == ModelType;

    public override bool MatchesDisModelNumber(string? modelNumber) =>
        G9N9NProtocol.IdentifyModelFromDisModelNumber(modelNumber) == ModelType;

    public override bool CanRefineModelTypeFrom(RemoteModelType currentModel) =>
        currentModel != RemoteModelType.GoogleZTKAIR57;

    public override RemoteHidDecodeResult DecodeHidReport(ReadOnlySpan<byte> report)
    {
        bool ok = G9N9NProtocol.TryParseReport(report, out var buttons, ModelType);
        return new RemoteHidDecodeResult(ok, buttons);
    }

    public override List<ButtonMapping> CreateDefaultMappings()
    {
        var list = new List<ButtonMapping>();
        AddDefaultMapping(list, RemoteButton.Power, ButtonAction.DeleteBackward);
        AddDefaultMapping(list, RemoteButton.Up, ButtonAction.ArrowUp);
        AddDefaultMapping(list, RemoteButton.Left, ButtonAction.ArrowLeft);
        AddDefaultMapping(list, RemoteButton.Ok, ButtonAction.OpenShortcutWheel, ButtonAction.ReturnKey);
        AddDefaultMapping(list, RemoteButton.Right, ButtonAction.ArrowRight);
        AddDefaultMapping(list, RemoteButton.Down, ButtonAction.ArrowDown);
        AddDefaultMapping(list, RemoteButton.Back, ButtonAction.Escape, ButtonAction.DeleteLine);
        AddDefaultMapping(list, RemoteButton.Home, ButtonAction.TaskView, ButtonAction.CycleVoiceInputMode);
        AddDefaultMapping(list, RemoteButton.VolumeUp, ButtonAction.VolumeUp);
        AddDefaultMapping(list, RemoteButton.VolumeDown, ButtonAction.VolumeDown);
        AddDefaultMapping(list, RemoteButton.Mute, ButtonAction.ReturnKey, ButtonAction.CommandReturn);
        AddDefaultMapping(list, RemoteButton.YouTube, ButtonAction.PreviousTrack);
        AddDefaultMapping(list, RemoteButton.Netflix, ButtonAction.NextTrack);
        AddDefaultMapping(list, RemoteButton.Input, ButtonAction.PlayPause);
        return list;
    }

    /// <summary>
    /// Mirrors the macOS Safari/Chrome browser presets for Chrome and Edge.
    /// Matching uses the preset executable name so per-user and custom install
    /// paths receive the same shortcuts.
    /// </summary>
    public override List<ApplicationButtonProfile> CreateDefaultApplicationProfiles() =>
        BrowserMappingDefaults.Create(ModelType);

    public override bool TryMigrateMappingsOnRefinement(
        RemoteModelType previousModel,
        List<ButtonMapping>? existingMappings,
        out List<ButtonMapping>? replacementMappings)
    {
        if (previousModel == RemoteModelType.GoogleGY3LE)
        {
            var customMapping = existingMappings?.FirstOrDefault(m => m.Button == RemoteButton.Custom);
            bool hasInput = existingMappings?.Any(m => m.Button == RemoteButton.Input) == true;
            if (customMapping != null && !hasInput)
            {
                customMapping.Button = RemoteButton.Input;
            }
            replacementMappings = null;
            return false;
        }

        if (previousModel == RemoteModelType.Unknown)
        {
            var defaults = CreateDefaultMappings();
            if (existingMappings is { Count: > 0 })
            {
                var provisional = RemoteDevice.CreateDefaultMappings(RemoteModelType.Unknown)
                    .ToDictionary(m => m.Button);
                var existingByButton = new Dictionary<RemoteButton, ButtonMapping>();
                foreach (var mapping in existingMappings)
                {
                    existingByButton.TryAdd(mapping.Button, mapping);
                }
                ButtonTrigger[] triggers = [ButtonTrigger.SingleClick, ButtonTrigger.DoubleClick, ButtonTrigger.LongPress];
                foreach (var target in defaults)
                {
                    if (!existingByButton.TryGetValue(target.Button, out var saved)) continue;
                    provisional.TryGetValue(target.Button, out var prov);
                    foreach (var trigger in triggers)
                    {
                        var savedAction = saved.GetConfiguredAction(trigger);
                        var provAction = prov?.GetConfiguredAction(trigger) ?? ConfiguredButtonAction.Disabled;
                        if (!savedAction.Equals(provAction))
                        {
                            target.SetConfiguredAction(trigger, savedAction);
                        }
                    }
                }
            }
            replacementMappings = defaults;
            return true;
        }

        replacementMappings = null;
        return false;
    }

    public override void MigrateApplicationProfileOverridesOnRefinement(
        RemoteModelType previousModel,
        List<ApplicationButtonProfile>? profiles)
    {
        if (previousModel == RemoteModelType.GoogleGY3LE)
        {
            RenameApplicationOverrideButton(profiles, RemoteButton.Custom, RemoteButton.Input);
        }
    }
}
