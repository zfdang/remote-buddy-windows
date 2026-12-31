// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;

namespace RemoteBuddy.Core.Remotes.G10SProBT;

public sealed class G10SProBTDefinition : RemoteDefinitionBase
{
    private static readonly string[] GuideSteps =
    [
        "Devices_Guide_G10S_1",
        "Devices_Guide_G10S_2",
        "Devices_Guide_G10S_3"
    ];

    private static readonly RemoteCapabilities SharedCapabilities = new(
        SupportsSmartToggleVoiceMode: false,
        SuppressesAcSearchKey: true,
        DropsMultiKeyReleaseFrames: false,
        UsesPreparsedConsumerHid: false,
        RequiresPnpVersionReadBeforeVoice: false,
        SupportsAtvvMicExtendKeepalive: true,
        SuppressesBrowserHomeKey: true,
        RequiresAudioDcBlocker: true,
        StopsOnSecondPressAudioStart: true,
        SupportsHidVoiceSearchFallback: true);

    // Align extra buttons to their physical left/right and top-to-bottom positions
    // on the G10S Pro BT remote, and omit Home because it is only emitted via long press
    // on the shared Back/Home physical key (short press emits Back, which cancels the overlay).
    private static readonly RemoteCommonPhraseLayout SharedLayout = new(
        SupportsBaseButtons: true,
        ExtraButtonRows:
        [
            [null, RemoteButton.Menu],
            [RemoteButton.PageUp, RemoteButton.VolumeUp],
            [RemoteButton.PageDown, RemoteButton.VolumeDown],
            [RemoteButton.Delete, RemoteButton.Mute]
        ]);

    private static readonly RemoteMappingCanvasSpec CanvasSpec = new(
        CanvasHeight: 820,
        RemoteSize: new RemoteSizeSpec(170, 511),
        VoicePlacement: new RemoteVoicePlacementSpec(RemoteMappingSide.Right, new NormalizedPoint(0.499, 0.544), 0.655),
        ButtonPlacements:
        [
            new(RemoteButton.Power, RemoteMappingSide.Left, new NormalizedPoint(0.325, 0.101), 0.068),
            new(RemoteButton.PlayPause, RemoteMappingSide.Left, new NormalizedPoint(0.325, 0.160), 0.176),
            new(RemoteButton.Up, RemoteMappingSide.Left, new NormalizedPoint(0.500, 0.221), 0.284),
            new(RemoteButton.Left, RemoteMappingSide.Left, new NormalizedPoint(0.280, 0.295), 0.392),
            new(RemoteButton.Home, RemoteMappingSide.Left, new NormalizedPoint(0.225, 0.427), 0.500),
            new(RemoteButton.Back, RemoteMappingSide.Left, new NormalizedPoint(0.335, 0.427), 0.608),
            new(RemoteButton.PageUp, RemoteMappingSide.Left, new NormalizedPoint(0.251, 0.501), 0.716),
            new(RemoteButton.PageDown, RemoteMappingSide.Left, new NormalizedPoint(0.252, 0.583), 0.824),
            new(RemoteButton.Delete, RemoteMappingSide.Left, new NormalizedPoint(0.376, 0.664), 0.932),

            new(RemoteButton.Right, RemoteMappingSide.Right, new NormalizedPoint(0.721, 0.294), 0.095),
            new(RemoteButton.Ok, RemoteMappingSide.Right, new NormalizedPoint(0.500, 0.295), 0.207),
            new(RemoteButton.Down, RemoteMappingSide.Right, new NormalizedPoint(0.502, 0.368), 0.319),
            new(RemoteButton.Menu, RemoteMappingSide.Right, new NormalizedPoint(0.670, 0.425), 0.431),
            new(RemoteButton.VolumeUp, RemoteMappingSide.Right, new NormalizedPoint(0.749, 0.503), 0.543),
            new(RemoteButton.VolumeDown, RemoteMappingSide.Right, new NormalizedPoint(0.750, 0.586), 0.767),
            new(RemoteButton.Mute, RemoteMappingSide.Right, new NormalizedPoint(0.630, 0.666), 0.879)
        ]);

    private static readonly Dictionary<RemoteButton, NativeKeyPolicy> NativePolicies =
        new Dictionary<RemoteButton, NativeKeyPolicy>
        {
            [RemoteButton.Voice] = NativeKeyPolicy.For(NativeKeyBehavior.BrowserSearch),
            [RemoteButton.Home] = NativeKeyPolicy.For(NativeKeyBehavior.BrowserHome),
            [RemoteButton.Back] = NativeKeyPolicy.For(NativeKeyBehavior.BrowserBack),
            [RemoteButton.Mute] = NativeKeyPolicy.For(NativeKeyBehavior.Mute),
            [RemoteButton.VolumeUp] = NativeKeyPolicy.For(NativeKeyBehavior.VolumeUp),
            [RemoteButton.VolumeDown] = NativeKeyPolicy.For(NativeKeyBehavior.VolumeDown),
            [RemoteButton.PlayPause] = NativeKeyPolicy.For(NativeKeyBehavior.MediaPlayPause),
            [RemoteButton.Menu] = NativeKeyPolicy.For(NativeKeyBehavior.Apps),
        };

    public override RemoteModelType ModelType => RemoteModelType.G10SProBT;
    public override string IllustrationResourcePath => "/Resources/G10SProBTIllustration.png";
    public override string MappingDeviceNoteKey => "Mapping_DeviceNote_G10S";
    public override IReadOnlyList<ushort> VendorIds { get; } = [G10SProBTProtocol.VendorId];
    // ProductIds intentionally left empty: G10S Pro BT shares 0x620A:0x0407 with T1Remote,
    // so bare VID/PID inference continues to resolve to T1Remote while G10S is matched by
    // Bluetooth name or HID path keywords.
    public override IReadOnlyList<ushort> ProductIds { get; } = [];
    public override IReadOnlyList<string> HidPathKeywords { get; } = ["G10_REMOTE", "G10-REMOTE", "G10S", "G10"];
    protected override string UsageGuideTitleKey => "Devices_Guide_G10S_Title";
    protected override IReadOnlyList<string> UsageGuideStepKeys => GuideSteps;

    public override RemoteCapabilities Capabilities => SharedCapabilities;
    public override RemoteMappingCanvasSpec MappingCanvas => CanvasSpec;
    public override RemoteCommonPhraseLayout CommonPhraseLayout => SharedLayout;
    public override IReadOnlyDictionary<RemoteButton, NativeKeyPolicy> NativeKeys => NativePolicies;
    // COL04 Air Mouse is non-managed (no RemoteButton, Report 4 ignored by the protocol),
    // so the WUDFHost Hook leaves its reports untouched for native Windows handling.
    public override HidHookNonManagedSpec HookNonManaged { get; } = new(
        CopyReportIds: [G10SProBTProtocol.MouseReportId],
        HogpReportLengths: [5],
        HogpExcludedFirstBytes: [G10SProBTProtocol.ConsumerReportId]);

    public override string GetDisplayName() => AppLocalization.Get("Device_Model_G10S");

    public override bool MatchesBluetoothName(string? name) => G10SProBTProtocol.IsCandidate(name);

    public override bool MatchesPnpId(ushort vendorId, ushort productId) => false;

    public override bool TryMapConsumerUsage(ushort usage, out RemoteButton button)
    {
        if (usage == G10SProBTProtocol.VoiceSearchConsumerUsage)
        {
            button = RemoteButton.None;
            return false;
        }
        return G10SProBTProtocol.TryMapConsumerUsage(usage, out button);
    }

    public override RemoteHidDecodeResult DecodeHidReport(ReadOnlySpan<byte> report)
    {
        bool ok = G10SProBTProtocol.TryParseReport(report, out var buttons, out bool voiceHoldPressed);
        return new RemoteHidDecodeResult(ok, buttons, voiceHoldPressed);
    }

    public override bool IsSpecialVoiceSearchHidReport(ReadOnlySpan<byte> report) =>
        (report.Length is 3 or 5 &&
         report[0] == G10SProBTProtocol.ConsumerReportId &&
         BinaryPrimitives.ReadUInt16LittleEndian(report[1..]) == G10SProBTProtocol.VoiceSearchConsumerUsage) ||
        (report.Length == 2 &&
         BinaryPrimitives.ReadUInt16LittleEndian(report) == G10SProBTProtocol.VoiceSearchConsumerUsage);

    public override List<ApplicationButtonProfile> CreateDefaultApplicationProfiles() =>
        BrowserMappingDefaults.Create(ModelType);

    public override List<ButtonMapping> CreateDefaultMappings()
    {
        var list = new List<ButtonMapping>();
        // All HID buttons are intercepted by the Frida hook and replayed by the app with
        // their native key equivalents; no button relies on native HID passthrough.
        // Menu intercepts UsageApplication (0x65) in WUDFHost and opens Common Phrases on single click;
        // its long press toggles hardware backlight in firmware, so long press stays Disabled.
        // Power (COL03 HID System Control 0x81 SystemPowerDown) is zeroed by the WUDFHost hook,
        // so the kernel power manager never sees it; the app leaves it Disabled by default and
        // keeps the button fully configurable. Air mouse (COL04 / Report 4) is non-managed
        // and left untouched by the hook so Windows keeps native mouse behavior.
        // Back shares a physical key with Home (long press emits Home in firmware), so Back stays single-click.
        AddDefaultMapping(list, RemoteButton.Power, ButtonAction.Disabled, longPressOverride: ButtonAction.Disabled);
        AddDefaultMapping(list, RemoteButton.PlayPause, ButtonAction.PlayPause);
        AddDefaultMapping(list, RemoteButton.Up, ButtonAction.ArrowUp);
        AddDefaultMapping(list, RemoteButton.Left, ButtonAction.ArrowLeft);
        AddDefaultMapping(list, RemoteButton.Ok, ButtonAction.ReturnKey, longPressOverride: ButtonAction.CommandReturn);
        AddDefaultMapping(list, RemoteButton.Right, ButtonAction.ArrowRight);
        AddDefaultMapping(list, RemoteButton.Down, ButtonAction.ArrowDown);
        AddDefaultMapping(list, RemoteButton.Back, ButtonAction.Escape, longPressOverride: ButtonAction.Disabled, doubleClickOverride: ButtonAction.Disabled);
        AddDefaultMapping(list, RemoteButton.Home, ButtonAction.TaskView, longPressOverride: ButtonAction.Disabled, doubleClickOverride: ButtonAction.Disabled);
        AddDefaultMapping(list, RemoteButton.Menu, ButtonAction.OpenCommonPhrases, longPressOverride: ButtonAction.Disabled, doubleClickOverride: ButtonAction.Disabled);
        AddDefaultMapping(list, RemoteButton.PageUp, ButtonAction.PageUp, longPressOverride: ButtonAction.RepeatSingleClick);
        AddDefaultMapping(list, RemoteButton.PageDown, ButtonAction.PageDown, longPressOverride: ButtonAction.RepeatSingleClick);
        AddDefaultMapping(list, RemoteButton.VolumeUp, ButtonAction.VolumeUp);
        AddDefaultMapping(list, RemoteButton.VolumeDown, ButtonAction.VolumeDown);
        AddDefaultMapping(list, RemoteButton.Delete, ButtonAction.DeleteBackward, longPressOverride: ButtonAction.RepeatSingleClick);
        AddDefaultMapping(list, RemoteButton.Mute, ButtonAction.VolumeMute, ButtonAction.CycleVoiceInputMode);
        return list;
    }
}
