// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Remotes.T1Remote;

public sealed class T1RemoteDefinition : RemoteDefinitionBase
{
    private static readonly string[] GuideSteps =
    [
        "Devices_Guide_T1_1",
        "Devices_Guide_T1_2",
        "Devices_Guide_T1_3"
    ];

    private static readonly RemoteCapabilities SharedCapabilities = new(
        SupportsSmartToggleVoiceMode: false,
        HasNativeKeyboardNavigation: true,
        SuppressesAcSearchKey: true,
        DropsMultiKeyReleaseFrames: false,
        UsesPreparsedConsumerHid: false,
        UsesGoogleEtwCapture: false,
        UsesLowNibbleFirstAdpcm: false,
        RequiresPnpVersionReadBeforeVoice: false);

    private static readonly RemoteCommonPhraseLayout SharedLayout = new(
        SupportsBaseButtons: false,
        ExtraButtonRows:
        [
            [RemoteButton.Mute, RemoteButton.Home]
        ]);

    private static readonly RemoteMappingCanvasSpec CanvasSpec = new(
        CanvasHeight: 670,
        RemoteSize: new RemoteSizeSpec(156, 156.0 * 1443.0 / 480.0),
        VoicePlacement: new RemoteVoicePlacementSpec(RemoteMappingSide.Right, new NormalizedPoint(0.689, 0.373), 0.57),
        ButtonPlacements:
        [
            new(RemoteButton.Back, RemoteMappingSide.Left, new NormalizedPoint(0.284, 0.374), 0.36),
            new(RemoteButton.Mute, RemoteMappingSide.Left, new NormalizedPoint(0.291, 0.494), 0.56),

            new(RemoteButton.Power, RemoteMappingSide.Right, new NormalizedPoint(0.763, 0.070), 0.08),
            new(RemoteButton.VolumeUp, RemoteMappingSide.Right, new NormalizedPoint(0.985, 0.192), 0.22),
            new(RemoteButton.VolumeDown, RemoteMappingSide.Right, new NormalizedPoint(0.985, 0.256), 0.37),
            new(RemoteButton.Home, RemoteMappingSide.Right, new NormalizedPoint(0.690, 0.495), 0.76),
            new(RemoteButton.Menu, RemoteMappingSide.Right, new NormalizedPoint(0.690, 0.604), 0.91)
        ]);

    public override RemoteModelType ModelType => RemoteModelType.T1Remote;
    public override string IllustrationResourcePath => "/Resources/T1RemoteIllustration.png";
    public override string MappingDeviceNoteKey => "Mapping_DeviceNote_T1";
    public override string? MappingNoticeKey => "Mapping_T1Notice";
    protected override string UsageGuideTitleKey => "Devices_Guide_T1_Title";
    protected override IReadOnlyList<string> UsageGuideStepKeys => GuideSteps;
    public override RemoteCapabilities Capabilities => SharedCapabilities;
    public override RemoteMappingCanvasSpec MappingCanvas => CanvasSpec;
    public override RemoteCommonPhraseLayout CommonPhraseLayout => SharedLayout;

    public override string GetDisplayName() => AppLocalization.Get("Device_Model_T1");

    public override List<ButtonMapping> CreateDefaultMappings()
    {
        var list = new List<ButtonMapping>();
        // T1 front-panel 6 customizable buttons (Menu/OK/arrows and rear keyboard stay native).
        AddDefaultMapping(list, RemoteButton.Power, ButtonAction.DeleteBackward);
        AddDefaultMapping(list, RemoteButton.Back, ButtonAction.Escape);
        AddDefaultMapping(list, RemoteButton.Home, ButtonAction.TaskView);
        AddDefaultMapping(list, RemoteButton.VolumeUp, ButtonAction.VolumeUp);
        AddDefaultMapping(list, RemoteButton.VolumeDown, ButtonAction.VolumeDown);
        AddDefaultMapping(list, RemoteButton.Mute, ButtonAction.VolumeMute);
        return list;
    }
}
