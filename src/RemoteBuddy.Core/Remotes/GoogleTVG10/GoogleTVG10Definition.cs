// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Remotes.GoogleTVG10;

/// <summary>
/// Google TV G10 Reference Remote (Ohsung Electronics / TW Electronics reference design,
/// BLE advertised name <c>B21</c>, VID/PID <c>0957:0006</c>, firmware
/// <c>1836_HRM2302_230728X</c>, ATVV v1.0 with 8 kHz IMA-ADPCM and 20-byte raw ADPCM frames).
/// </summary>
public sealed class GoogleTVG10Definition : RemoteDefinitionBase
{
    public const ushort VendorId = 0x0957;
    public const ushort ProductId = 0x0006;

    private static readonly string[] GuideSteps =
    [
        "Devices_Guide_GoogleTVG10_1",
        "Devices_Guide_GoogleTVG10_2"
    ];

    private static readonly RemoteCapabilities SharedCapabilities = new(
        SupportsSmartToggleVoiceMode: true,
        SuppressesAcSearchKey: false,
        DropsMultiKeyReleaseFrames: false,
        UsesPreparsedConsumerHid: false,
        RequiresPnpVersionReadBeforeVoice: false,
        SupportsAtvvMicExtendKeepalive: true,
        SuppressesBrowserHomeKey: true,
        RequiresAudioDcBlocker: true,
        StopsOnSecondPressAudioStart: false,
        SupportsHidVoiceSearchFallback: false);

    private static readonly RemoteCommonPhraseLayout SharedLayout = new(
        SupportsBaseButtons: true,
        ExtraButtonRows:
        [
            [RemoteButton.Bookmark, RemoteButton.Settings],
            [RemoteButton.Home, RemoteButton.Mute],
            [RemoteButton.ChannelUp, RemoteButton.ChannelDown],
            [RemoteButton.YouTube, RemoteButton.Netflix],
            [RemoteButton.PrimeVideo, RemoteButton.GooglePlay]
        ]);

    // 21 customizable buttons + 1 voice card = 22 cards (11 left, 11 right).
    // Match the 211 × 775 cutout (h/w = 3.6730, 170 × 624 = 3.6706).
    // Keep right-column TargetY ordered monotonically by Anchor.Y (ChannelUp -> Mute -> ChannelDown)
    // so leader lines never cross.
    private static readonly RemoteMappingCanvasSpec CanvasSpec = new(
        CanvasHeight: 1000,
        RemoteSize: new RemoteSizeSpec(170, 624),
        VoicePlacement: new RemoteVoicePlacementSpec(RemoteMappingSide.Right, new NormalizedPoint(0.500, 0.138), 0.138),
        ButtonPlacements:
        [
            new(RemoteButton.Power, RemoteMappingSide.Left, new NormalizedPoint(0.202, 0.053), 0.048),
            new(RemoteButton.Bookmark, RemoteMappingSide.Left, new NormalizedPoint(0.215, 0.156), 0.138),
            new(RemoteButton.Up, RemoteMappingSide.Left, new NormalizedPoint(0.500, 0.218), 0.229),
            new(RemoteButton.Left, RemoteMappingSide.Left, new NormalizedPoint(0.235, 0.291), 0.319),
            new(RemoteButton.Ok, RemoteMappingSide.Left, new NormalizedPoint(0.500, 0.291), 0.410),
            new(RemoteButton.Back, RemoteMappingSide.Left, new NormalizedPoint(0.215, 0.425), 0.500),
            new(RemoteButton.Home, RemoteMappingSide.Left, new NormalizedPoint(0.500, 0.444), 0.590),
            new(RemoteButton.VolumeUp, RemoteMappingSide.Left, new NormalizedPoint(0.215, 0.525), 0.681),
            new(RemoteButton.VolumeDown, RemoteMappingSide.Left, new NormalizedPoint(0.215, 0.610), 0.771),
            new(RemoteButton.YouTube, RemoteMappingSide.Left, new NormalizedPoint(0.280, 0.690), 0.862),
            new(RemoteButton.PrimeVideo, RemoteMappingSide.Left, new NormalizedPoint(0.280, 0.745), 0.952),
            new(RemoteButton.Input, RemoteMappingSide.Right, new NormalizedPoint(0.805, 0.053), 0.048),
            new(RemoteButton.Settings, RemoteMappingSide.Right, new NormalizedPoint(0.785, 0.156), 0.229),
            new(RemoteButton.Right, RemoteMappingSide.Right, new NormalizedPoint(0.765, 0.291), 0.319),
            new(RemoteButton.Down, RemoteMappingSide.Right, new NormalizedPoint(0.500, 0.362), 0.410),
            new(RemoteButton.LiveTv, RemoteMappingSide.Right, new NormalizedPoint(0.785, 0.425), 0.500),
            new(RemoteButton.ChannelUp, RemoteMappingSide.Right, new NormalizedPoint(0.785, 0.525), 0.590),
            new(RemoteButton.Mute, RemoteMappingSide.Right, new NormalizedPoint(0.500, 0.564), 0.681),
            new(RemoteButton.ChannelDown, RemoteMappingSide.Right, new NormalizedPoint(0.785, 0.610), 0.771),
            new(RemoteButton.Netflix, RemoteMappingSide.Right, new NormalizedPoint(0.720, 0.690), 0.862),
            new(RemoteButton.GooglePlay, RemoteMappingSide.Right, new NormalizedPoint(0.720, 0.745), 0.952)
        ]);

    private static readonly Dictionary<RemoteButton, NativeKeyPolicy> NativePolicies =
        new Dictionary<RemoteButton, NativeKeyPolicy>
        {
            [RemoteButton.Home] = NativeKeyPolicy.For(NativeKeyBehavior.BrowserHome),
            [RemoteButton.Back] = NativeKeyPolicy.For(NativeKeyBehavior.BrowserBack),
            [RemoteButton.Mute] = NativeKeyPolicy.For(NativeKeyBehavior.Mute),
            [RemoteButton.VolumeUp] = NativeKeyPolicy.For(NativeKeyBehavior.VolumeUp),
            [RemoteButton.VolumeDown] = NativeKeyPolicy.For(NativeKeyBehavior.VolumeDown),
        };

    public override RemoteModelType ModelType => RemoteModelType.GoogleTVG10;
    public override string IllustrationResourcePath => "/Resources/GoogleTVG10Illustration.png";
    public override string MappingDeviceNoteKey => "Mapping_DeviceNote_GoogleTVG10";
    public override IReadOnlyList<ushort> VendorIds { get; } = [VendorId];
    public override IReadOnlyList<ushort> ProductIds { get; } = [ProductId];
    protected override string UsageGuideTitleKey => "Devices_Guide_GoogleTVG10_Title";
    protected override IReadOnlyList<string> UsageGuideStepKeys => GuideSteps;
    protected override string HandsFreeGuideStepKey => "Devices_Guide_GoogleTVG10_3";

    public override RemoteCapabilities Capabilities => SharedCapabilities;
    public override RemoteMappingCanvasSpec MappingCanvas => CanvasSpec;
    public override RemoteCommonPhraseLayout CommonPhraseLayout => SharedLayout;
    public override IReadOnlyDictionary<RemoteButton, NativeKeyPolicy> NativeKeys => NativePolicies;
    public override string GetDisplayName() => AppLocalization.Get("Device_Model_GoogleTVG10");

    // Keep strictly disjoint from G10S Pro BT (`G10_REMOTE` / `G10S Pro BT`).
    public static bool IsCandidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var words = name.Trim().ToLowerInvariant().Replace('_', ' ').Replace('-', ' ')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", words) is
            "b21" or
            "google tv g10" or
            "google g10" or
            "google g10 remote" or
            "google tv g10 remote" or
            "onn voice remote" or
            "onn google tv" or
            "onn 4k remote" or
            "onn remote";
    }

    public override bool MatchesBluetoothName(string? name) => IsCandidateName(name);

    public override bool MatchesPnpId(ushort vendorId, ushort productId) =>
        vendorId == VendorId && productId == ProductId;

    public override bool CanRefineModelTypeFrom(RemoteModelType currentModel) =>
        currentModel == RemoteModelType.Unknown;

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
            0x0079 => RemoteButton.PrimeVideo,
            0x007A => RemoteButton.GooglePlay,
            _ => RemoteButton.None
        };
        return button != RemoteButton.None;
    }

    /// <summary>
    /// Firmware <c>1836_HRM2302_230728X</c> sends Volume+ (<c>0x80</c>) and Volume- (<c>0x81</c>)
    /// as 3-byte Consumer payloads on Report ID 2 (whose descriptor declares 6-byte Keyboard reports).
    /// </summary>
    public static bool IsReport2VolumeQuirk(ReadOnlySpan<byte> report, out RemoteHidDecodeResult result)
    {
        if (report.Length == 4 && report[0] == 2 && report[2] == 0 && report[3] == 0)
        {
            switch (report[1])
            {
                case 0x80:
                    result = new(true, [RemoteButton.VolumeUp]);
                    return true;
                case 0x81:
                    result = new(true, [RemoteButton.VolumeDown]);
                    return true;
                case 0x00:
                    result = new(true, []);
                    return true;
            }
        }

        result = default;
        return false;
    }

    public override RemoteHidDecodeResult DecodeHidReport(ReadOnlySpan<byte> report)
    {
        if (IsReport2VolumeQuirk(report, out var quirkResult))
            return quirkResult;

        // Report 1 carries a little-endian consumer usage and an optional button byte.
        if (report.Length is 3 or 4 && report[0] == 1)
            report = report[1..];
        else if (report.Length is not (2 or 3))
            return new(false, []);

        ushort usage = BinaryPrimitives.ReadUInt16LittleEndian(report);
        return usage switch
        {
            0 => new(true, []),
            _ when TryMapConsumerUsage(usage, out var button) => new(true, [button]),
            _ => new(false, [])
        };
    }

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
        AddDefaultMapping(list, RemoteButton.PrimeVideo, ButtonAction.Disabled);
        AddDefaultMapping(list, RemoteButton.GooglePlay, ButtonAction.Disabled);
        return list;
    }
}
