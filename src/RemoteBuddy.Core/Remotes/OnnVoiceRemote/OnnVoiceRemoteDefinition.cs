// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;

namespace RemoteBuddy.Core.Remotes.OnnVoiceRemote;

public sealed class OnnVoiceRemoteDefinition : RemoteDefinitionBase
{
    private static readonly string[] GuideSteps =
    [
        "Devices_Guide_Onn_1",
        "Devices_Guide_Onn_2",
        "Devices_Guide_Onn_3"
    ];

    private static readonly RemoteCapabilities SharedCapabilities = new(
        SupportsSmartToggleVoiceMode: false,
        SuppressesAcSearchKey: true,
        DropsMultiKeyReleaseFrames: false,
        UsesPreparsedConsumerHid: false,
        RequiresPnpVersionReadBeforeVoice: false,
        SupportsAtvvMicExtendKeepalive: false,
        SuppressesBrowserHomeKey: true,
        RequiresAudioDcBlocker: false,
        StopsOnSecondPressAudioStart: true,
        SupportsHidVoiceSearchFallback: true);

    private static readonly RemoteCommonPhraseLayout SharedLayout = new(
        SupportsBaseButtons: true,
        ExtraButtonRows:
        [
            [RemoteButton.Bookmark, RemoteButton.Settings],
            [RemoteButton.ChannelUp, RemoteButton.ChannelDown],
            [RemoteButton.DisneyPlus, RemoteButton.HboMax]
        ]);

    private static readonly RemoteMappingCanvasSpec CanvasSpec = new(
        CanvasHeight: 1000,
        RemoteSize: new RemoteSizeSpec(170, 624),
        VoicePlacement: new RemoteVoicePlacementSpec(RemoteMappingSide.Right, new NormalizedPoint(0.500, 0.136), 0.138),
        ButtonPlacements:
        [
            new(RemoteButton.Power, RemoteMappingSide.Left, new NormalizedPoint(0.200, 0.056), 0.048),
            new(RemoteButton.Bookmark, RemoteMappingSide.Left, new NormalizedPoint(0.220, 0.156), 0.138),
            new(RemoteButton.Up, RemoteMappingSide.Left, new NormalizedPoint(0.500, 0.215), 0.229),
            new(RemoteButton.Left, RemoteMappingSide.Left, new NormalizedPoint(0.240, 0.285), 0.319),
            new(RemoteButton.Ok, RemoteMappingSide.Left, new NormalizedPoint(0.500, 0.285), 0.410),
            new(RemoteButton.Back, RemoteMappingSide.Left, new NormalizedPoint(0.215, 0.421), 0.500),
            new(RemoteButton.Home, RemoteMappingSide.Left, new NormalizedPoint(0.500, 0.438), 0.590),
            new(RemoteButton.VolumeUp, RemoteMappingSide.Left, new NormalizedPoint(0.215, 0.520), 0.681),
            new(RemoteButton.VolumeDown, RemoteMappingSide.Left, new NormalizedPoint(0.215, 0.598), 0.771),
            new(RemoteButton.YouTube, RemoteMappingSide.Left, new NormalizedPoint(0.280, 0.682), 0.862),
            new(RemoteButton.DisneyPlus, RemoteMappingSide.Left, new NormalizedPoint(0.280, 0.741), 0.952),
            new(RemoteButton.Input, RemoteMappingSide.Right, new NormalizedPoint(0.800, 0.056), 0.048),
            new(RemoteButton.Settings, RemoteMappingSide.Right, new NormalizedPoint(0.780, 0.156), 0.229),
            new(RemoteButton.Right, RemoteMappingSide.Right, new NormalizedPoint(0.760, 0.285), 0.319),
            new(RemoteButton.Down, RemoteMappingSide.Right, new NormalizedPoint(0.500, 0.358), 0.410),
            new(RemoteButton.LiveTv, RemoteMappingSide.Right, new NormalizedPoint(0.785, 0.421), 0.500),
            new(RemoteButton.ChannelUp, RemoteMappingSide.Right, new NormalizedPoint(0.785, 0.520), 0.590),
            new(RemoteButton.Mute, RemoteMappingSide.Right, new NormalizedPoint(0.500, 0.558), 0.681),
            new(RemoteButton.ChannelDown, RemoteMappingSide.Right, new NormalizedPoint(0.785, 0.598), 0.771),
            new(RemoteButton.Netflix, RemoteMappingSide.Right, new NormalizedPoint(0.720, 0.682), 0.862),
            new(RemoteButton.HboMax, RemoteMappingSide.Right, new NormalizedPoint(0.720, 0.741), 0.952)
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
        };

    public override RemoteModelType ModelType => RemoteModelType.OnnVoiceRemote;
    public override string IllustrationResourcePath => "/Resources/OnnVoiceRemoteIllustration.png";
    public override string MappingDeviceNoteKey => "Mapping_DeviceNote_Onn";
    public override IReadOnlyList<ushort> VendorIds { get; } = [0x1D5A];
    public override IReadOnlyList<ushort> ProductIds { get; } = [0xC081];
    protected override string UsageGuideTitleKey => "Devices_Guide_Onn_Title";
    protected override IReadOnlyList<string> UsageGuideStepKeys => GuideSteps;

    public override RemoteCapabilities Capabilities => SharedCapabilities;
    public override RemoteMappingCanvasSpec MappingCanvas => CanvasSpec;
    public override RemoteCommonPhraseLayout CommonPhraseLayout => SharedLayout;
    public override IReadOnlyDictionary<RemoteButton, NativeKeyPolicy> NativeKeys => NativePolicies;
    public override string GetDisplayName() => AppLocalization.Get("Device_Model_Onn");

    public override bool MatchesBluetoothName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var words = name.Trim().ToLowerInvariant().Replace('_', ' ').Replace('-', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", words) is "tv ble remote" or "onn voice remote" or "onn google tv" or "onn 4k remote" or "onn remote";
    }

    public override bool MatchesPnpId(ushort vendorId, ushort productId) =>
        vendorId == VendorIds[0] && productId == ProductIds[0];

    // Neither the vendor nor a bare product number uniquely identifies this remote.
    public override bool MatchesHidPathByPidOrKeyword(string upperDevicePath) =>
        base.MatchesHidPathByVendor(upperDevicePath) && base.MatchesHidPathByPidOrKeyword(upperDevicePath);

    public override bool MatchesHidPathByVendor(string upperDevicePath) =>
        MatchesHidPathByPidOrKeyword(upperDevicePath);

    public override bool TryMapConsumerUsage(ushort usage, out RemoteButton button)
    {
        button = usage switch
        {
            0x0030 => RemoteButton.Power,
            0x01BB => RemoteButton.Input,
            0x022A => RemoteButton.Bookmark,
            0x0096 => RemoteButton.Settings,
            0x0041 => RemoteButton.Ok,
            0x0042 => RemoteButton.Up,
            0x0043 => RemoteButton.Down,
            0x0044 => RemoteButton.Left,
            0x0045 => RemoteButton.Right,
            0x0224 => RemoteButton.Back,
            0x0223 => RemoteButton.Home,
            0x008D => RemoteButton.LiveTv,
            0x0080 => RemoteButton.VolumeUp,
            0x00E9 => RemoteButton.VolumeUp,
            0x0081 => RemoteButton.VolumeDown,
            0x00EA => RemoteButton.VolumeDown,
            0x00E2 => RemoteButton.Mute,
            0x009C => RemoteButton.ChannelUp,
            0x009D => RemoteButton.ChannelDown,
            0x0077 => RemoteButton.YouTube,
            0x0078 => RemoteButton.Netflix,
            0x0079 => RemoteButton.DisneyPlus,
            0x007A => RemoteButton.HboMax,
            _ => RemoteButton.None
        };
        return button != RemoteButton.None;
    }

    // Report 1 carries a little-endian consumer usage and an optional button byte.
    // Only the consumer collection produces mapping events, including releases.
    private static ushort? ConsumerUsage(ReadOnlySpan<byte> report)
    {
        if (report.Length is 3 or 4 && report[0] == 1) report = report[1..];
        return report.Length is 2 or 3 ? BinaryPrimitives.ReadUInt16LittleEndian(report) : null;
    }

    public override bool IsSpecialVoiceSearchHidReport(ReadOnlySpan<byte> report) =>
        ConsumerUsage(report) == 0x0221;

    public override RemoteHidDecodeResult DecodeHidReport(ReadOnlySpan<byte> report) =>
        ConsumerUsage(report) switch
        {
            0 => new(true, []),
            0x0221 => new(true, [], true),
            ushort usage when TryMapConsumerUsage(usage, out var button) => new(true, [button]),
            _ => new(false, [])
        };

    public override List<ApplicationButtonProfile> CreateDefaultApplicationProfiles() =>
        BrowserMappingDefaults.Create(ModelType);

    public override List<ButtonMapping> CreateDefaultMappings()
    {
        var list = new List<ButtonMapping>();
        AddDefaultMapping(list, RemoteButton.Power, ButtonAction.DeleteBackward);
        AddDefaultMapping(list, RemoteButton.Input, ButtonAction.PlayPause);
        AddDefaultMapping(list, RemoteButton.Bookmark, ButtonAction.Disabled);
        AddDefaultMapping(list, RemoteButton.Settings, ButtonAction.Disabled);
        AddDefaultMapping(list, RemoteButton.Ok, ButtonAction.ReturnKey, ButtonAction.CommandReturn);
        AddDefaultMapping(list, RemoteButton.Up, ButtonAction.ArrowUp);
        AddDefaultMapping(list, RemoteButton.Down, ButtonAction.ArrowDown);
        AddDefaultMapping(list, RemoteButton.Left, ButtonAction.ArrowLeft);
        AddDefaultMapping(list, RemoteButton.Right, ButtonAction.ArrowRight);
        AddDefaultMapping(list, RemoteButton.Back, ButtonAction.Escape, ButtonAction.DeleteLine);
        AddDefaultMapping(list, RemoteButton.Home, ButtonAction.TaskView, ButtonAction.CycleVoiceInputMode);
        AddDefaultMapping(list, RemoteButton.LiveTv, ButtonAction.OpenCommonPhrases);
        AddDefaultMapping(list, RemoteButton.VolumeUp, ButtonAction.VolumeUp);
        AddDefaultMapping(list, RemoteButton.VolumeDown, ButtonAction.VolumeDown);
        AddDefaultMapping(list, RemoteButton.Mute, ButtonAction.ReturnKey, ButtonAction.CommandReturn);
        AddDefaultMapping(list, RemoteButton.ChannelUp, ButtonAction.ScrollUp);
        AddDefaultMapping(list, RemoteButton.ChannelDown, ButtonAction.ScrollDown);
        AddDefaultMapping(list, RemoteButton.YouTube, ButtonAction.PreviousTrack);
        AddDefaultMapping(list, RemoteButton.Netflix, ButtonAction.NextTrack);
        AddDefaultMapping(list, RemoteButton.DisneyPlus, ButtonAction.Disabled);
        AddDefaultMapping(list, RemoteButton.HboMax, ButtonAction.Disabled);
        return list;
    }
}
