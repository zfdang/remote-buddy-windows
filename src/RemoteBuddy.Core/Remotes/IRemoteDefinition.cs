// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Remotes;

/// <summary>
/// Self-contained specification for a remote control model (identity, capabilities, layout, defaults, and phrase grid).
/// </summary>
public interface IRemoteDefinition
{
    RemoteModelType ModelType { get; }
    string IllustrationResourcePath { get; }
    string MappingDeviceNoteKey { get; }
    string? MappingNoticeKey { get; }
    string EtwSilentCaptureKey { get; }

    RemoteCapabilities Capabilities { get; }
    RemoteMappingCanvasSpec MappingCanvas { get; }
    RemoteCommonPhraseLayout CommonPhraseLayout { get; }

    string GetDisplayName();
    RemoteUsageGuide GetUsageGuide();
    string GetMappingDeviceNote();
    string? GetMappingNotice();

    List<ButtonMapping> CreateDefaultMappings();

    bool TryMigrateMappingsOnRefinement(
        RemoteModelType previousModel,
        List<ButtonMapping>? existingMappings,
        out List<ButtonMapping>? replacementMappings);
}

public abstract class RemoteDefinitionBase : IRemoteDefinition
{
    public abstract RemoteModelType ModelType { get; }
    public abstract string IllustrationResourcePath { get; }
    public abstract string MappingDeviceNoteKey { get; }
    public virtual string? MappingNoticeKey => null;
    public virtual string EtwSilentCaptureKey => "Device_Capture_SilentOther";

    protected abstract string UsageGuideTitleKey { get; }
    protected abstract IReadOnlyList<string> UsageGuideStepKeys { get; }

    public abstract RemoteCapabilities Capabilities { get; }
    public abstract RemoteMappingCanvasSpec MappingCanvas { get; }
    public abstract RemoteCommonPhraseLayout CommonPhraseLayout { get; }

    public abstract string GetDisplayName();

    public RemoteUsageGuide GetUsageGuide() => new(
        AppLocalization.Get(UsageGuideTitleKey),
        UsageGuideStepKeys.Select(AppLocalization.Get).ToArray());

    public string GetMappingDeviceNote() => AppLocalization.Get(MappingDeviceNoteKey);

    public string? GetMappingNotice() =>
        string.IsNullOrEmpty(MappingNoticeKey) ? null : AppLocalization.Get(MappingNoticeKey);

    public abstract List<ButtonMapping> CreateDefaultMappings();

    public virtual bool TryMigrateMappingsOnRefinement(
        RemoteModelType previousModel,
        List<ButtonMapping>? existingMappings,
        out List<ButtonMapping>? replacementMappings)
    {
        replacementMappings = null;
        return false;
    }

    protected static void AddDefaultMapping(
        List<ButtonMapping> list,
        RemoteButton button,
        ButtonAction singleAction,
        ButtonAction? longPressOverride = null)
    {
        bool repeats = singleAction != ButtonAction.Disabled &&
            button is RemoteButton.Up or RemoteButton.Down or RemoteButton.Left or RemoteButton.Right or
                RemoteButton.Power or RemoteButton.VolumeUp or RemoteButton.VolumeDown;
        var longPress = longPressOverride ?? (repeats ? ButtonAction.RepeatSingleClick : ButtonAction.Disabled);
        list.Add(new ButtonMapping
        {
            Button = button,
            SingleClick = new ConfiguredButtonAction { Action = singleAction },
            DoubleClick = ConfiguredButtonAction.Disabled,
            LongPress = new ConfiguredButtonAction { Action = longPress }
        });
    }
}
