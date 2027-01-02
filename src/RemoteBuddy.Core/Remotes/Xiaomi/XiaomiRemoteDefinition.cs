// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;

namespace RemoteBuddy.Core.Remotes.Xiaomi;

public abstract class XiaomiRemoteDefinitionBase : RemoteDefinitionBase
{
    private static readonly string[] GuideSteps = ["Devices_Guide_Xiaomi_1"];

    private static readonly RemoteCommonPhraseLayout SharedLayout = new(
        SupportsBaseButtons: true,
        ExtraButtonRows:
        [
            [null, RemoteButton.VolumeUp],
            [RemoteButton.Home, RemoteButton.VolumeDown],
            [RemoteButton.Menu, RemoteButton.LiveTv]
        ]);

    private static readonly RemoteMappingCanvasSpec CanvasSpec = new(
        CanvasHeight: 570,
        RemoteSize: new RemoteSizeSpec(218, 218.0 * 1030.0 / 508.0),
        VoicePlacement: new RemoteVoicePlacementSpec(RemoteMappingSide.Right, new NormalizedPoint(0.630, 0.099), 0.07),
        ButtonPlacements:
        [
            new(RemoteButton.Power, RemoteMappingSide.Left, new NormalizedPoint(0.386, 0.099), 0.08),
            new(RemoteButton.Up, RemoteMappingSide.Left, new NormalizedPoint(0.502, 0.179), 0.23),
            new(RemoteButton.Left, RemoteMappingSide.Left, new NormalizedPoint(0.362, 0.246), 0.38),
            new(RemoteButton.Back, RemoteMappingSide.Left, new NormalizedPoint(0.406, 0.389), 0.53),
            new(RemoteButton.Home, RemoteMappingSide.Left, new NormalizedPoint(0.406, 0.479), 0.68),
            new(RemoteButton.Menu, RemoteMappingSide.Left, new NormalizedPoint(0.406, 0.569), 0.83),

            new(RemoteButton.Right, RemoteMappingSide.Right, new NormalizedPoint(0.638, 0.246), 0.215),
            new(RemoteButton.Ok, RemoteMappingSide.Right, new NormalizedPoint(0.502, 0.246), 0.36),
            new(RemoteButton.Down, RemoteMappingSide.Right, new NormalizedPoint(0.502, 0.317), 0.505),
            new(RemoteButton.VolumeUp, RemoteMappingSide.Right, new NormalizedPoint(0.604, 0.390), 0.65),
            new(RemoteButton.VolumeDown, RemoteMappingSide.Right, new NormalizedPoint(0.604, 0.480), 0.795),
            new(RemoteButton.LiveTv, RemoteMappingSide.Right, new NormalizedPoint(0.604, 0.569), 0.94)
        ]);

    public override string IllustrationResourcePath => "/Resources/XiaomiRemoteIllustration.png";
    public override string MappingDeviceNoteKey => "Mapping_DeviceNote_Xiaomi";
    public override string? MappingNoticeKey => "Mapping_XiaomiNotice";
    public override IReadOnlyList<ushort> VendorIds { get; } = [XiaomiProtocol.VendorId];
    protected override string UsageGuideTitleKey => "Devices_Guide_Xiaomi_Title";
    protected override IReadOnlyList<string> UsageGuideStepKeys => GuideSteps;
    protected static readonly IReadOnlyDictionary<RemoteButton, NativeKeyPolicy> WithVoiceF5 =
        new Dictionary<RemoteButton, NativeKeyPolicy>
        {
            [RemoteButton.Voice] = NativeKeyPolicy.For(NativeKeyBehavior.Refresh),
            [RemoteButton.Back] = NativeKeyPolicy.For(NativeKeyBehavior.BrowserBack),
            [RemoteButton.VolumeUp] = NativeKeyPolicy.For(NativeKeyBehavior.VolumeUp),
            [RemoteButton.VolumeDown] = NativeKeyPolicy.For(NativeKeyBehavior.VolumeDown),
        };

    public override RemoteMappingCanvasSpec MappingCanvas => CanvasSpec;
    public override RemoteCommonPhraseLayout CommonPhraseLayout => SharedLayout;

    public override RemoteHidDecodeResult DecodeHidReport(ReadOnlySpan<byte> report)
    {
        bool ok = XiaomiProtocol.TryParseReport(report, out var buttons);
        return new RemoteHidDecodeResult(ok, buttons);
    }

    private bool IsXiaomiRemote => ModelType is RemoteModelType.XiaomiRC001 or RemoteModelType.XiaomiRC003;

    public override List<ApplicationButtonProfile> CreateDefaultApplicationProfiles() =>
        IsXiaomiRemote ? BrowserMappingDefaults.Create(ModelType) : [];

    public override List<ButtonMapping> CreateDefaultMappings()
    {
        var list = new List<ButtonMapping>();
        // All HID buttons are intercepted by the Frida hook and replayed by the app with
        // their native key equivalents; no button relies on native HID passthrough.
        AddDefaultMapping(list, RemoteButton.Power, ButtonAction.DeleteBackward);
        AddDefaultMapping(list, RemoteButton.Up, ButtonAction.ArrowUp);
        AddDefaultMapping(list, RemoteButton.Left, ButtonAction.ArrowLeft);
        AddDefaultMapping(list, RemoteButton.Ok, ButtonAction.ReturnKey,
            IsXiaomiRemote ? ButtonAction.CommandReturn : ButtonAction.Disabled);
        AddDefaultMapping(list, RemoteButton.Right, ButtonAction.ArrowRight);
        AddDefaultMapping(list, RemoteButton.Down, ButtonAction.ArrowDown);
        AddDefaultMapping(list, RemoteButton.Back, ButtonAction.Escape, ButtonAction.DeleteLine);
        AddDefaultMapping(list, RemoteButton.VolumeUp, ButtonAction.VolumeUp);
        AddDefaultMapping(list, RemoteButton.Home, ButtonAction.TaskView,
            IsXiaomiRemote ? ButtonAction.CycleVoiceInputMode : ButtonAction.Disabled);
        AddDefaultMapping(list, RemoteButton.VolumeDown, ButtonAction.VolumeDown);
        AddDefaultMapping(list, RemoteButton.Menu, ButtonAction.ContextMenu);
        AddDefaultMapping(list, RemoteButton.LiveTv, ButtonAction.PlayPause);
        return list;
    }
}

public sealed class XiaomiRC001Remote : XiaomiRemoteDefinitionBase
{
    private static readonly RemoteCapabilities SharedCapabilities = new();

    public override RemoteModelType ModelType => RemoteModelType.XiaomiRC001;
    public override IReadOnlyDictionary<RemoteButton, NativeKeyPolicy> NativeKeys => WithVoiceF5;
    public override RemoteCapabilities Capabilities => SharedCapabilities;
    public override string GetDisplayName() => AppLocalization.Get("Device_Model_XiaomiRC001");

    public override bool MatchesBluetoothName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string clean = name.Trim().ToLowerInvariant();
        // #629：不带「语音」「2 pro」后缀的裸名「小米蓝牙遥控器」对应 RC001。
        return clean.Contains("rc001") ||
               (clean.Contains("remote 2") && !clean.Contains("2 pro")) ||
               ((clean.Contains("遥控器2") || clean.Contains("小米蓝牙遥控器")) && !clean.Contains("2 pro"));
    }
}

public sealed class XiaomiRC003Remote : XiaomiRemoteDefinitionBase
{
    private static readonly RemoteCapabilities SharedCapabilities = new();

    public override RemoteModelType ModelType => RemoteModelType.XiaomiRC003;
    public override IReadOnlyDictionary<RemoteButton, NativeKeyPolicy> NativeKeys => WithVoiceF5;
    public override IReadOnlyList<ushort> ProductIds { get; } = [XiaomiProtocol.ProductId];
    public override RemoteCapabilities Capabilities => SharedCapabilities;
    public override string GetDisplayName() => AppLocalization.Get("Device_Model_XiaomiRC003");

    public override bool MatchesBluetoothName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string clean = name.Trim().ToLowerInvariant();
        return clean.Contains("rc003") || clean.Contains("2 pro") || clean.Contains("语音遥控器");
    }

    public override bool MatchesPnpId(ushort vendorId, ushort productId) =>
        vendorId == XiaomiProtocol.VendorId && productId == XiaomiProtocol.ProductId;
}
