// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;

namespace RemoteBuddy.Core.Remotes;

/// <summary>
/// Self-contained specification for a remote control model (identity, discovery, decoding, capabilities, layout, defaults, and phrase grid).
/// </summary>
public interface IRemoteDefinition
{
    RemoteModelType ModelType { get; }
    string IllustrationResourcePath { get; }
    string MappingDeviceNoteKey { get; }
    string? MappingNoticeKey { get; }

    IReadOnlyList<ushort> VendorIds { get; }
    IReadOnlyList<ushort> ProductIds { get; }
    IReadOnlyList<string> HidPathKeywords { get; }

    RemoteCapabilities Capabilities { get; }
    RemoteMappingCanvasSpec MappingCanvas { get; }
    RemoteCommonPhraseLayout CommonPhraseLayout { get; }

    /// <summary>
    /// Report classes that are non-managed by this definition; the WUDFHost Hook leaves their
    /// reports untouched for native Windows handling instead of zeroing them.
    /// </summary>
    HidHookNonManagedSpec HookNonManaged { get; }

    /// <summary>
    /// Native Windows key or consumer behavior emitted per physical button.
    /// </summary>
    IReadOnlyDictionary<RemoteButton, NativeKeyPolicy> NativeKeys { get; }

    string GetDisplayName();
    RemoteUsageGuide GetUsageGuide(G9N9NVoiceButtonMode mode = G9N9NVoiceButtonMode.SmartToggle);
    string GetMappingDeviceNote();
    string? GetMappingNotice();

    bool MatchesBluetoothName(string? name);
    bool MatchesPnpId(ushort vendorId, ushort productId);
    bool MatchesDisModelNumber(string? modelNumber);
    bool CanRefineModelTypeFrom(RemoteModelType currentModel);
    bool MatchesHidPathByPidOrKeyword(string upperDevicePath);
    bool MatchesHidPathByVendor(string upperDevicePath);
    bool MatchesHidDevicePath(string upperDevicePath);

    bool TryMapConsumerUsage(ushort usage, out RemoteButton button);
    RemoteHidDecodeResult DecodeHidReport(ReadOnlySpan<byte> report);
    bool ShouldLogRawDiagnosticReport(ReadOnlySpan<byte> report);
    bool IsSpecialVoiceSearchHidReport(ReadOnlySpan<byte> report);

    List<ButtonMapping> CreateDefaultMappings();
    List<ApplicationButtonProfile> CreateDefaultApplicationProfiles();

    bool TryMigrateMappingsOnRefinement(
        RemoteModelType previousModel,
        List<ButtonMapping>? existingMappings,
        out List<ButtonMapping>? replacementMappings);

    void MigrateApplicationProfileOverridesOnRefinement(
        RemoteModelType previousModel,
        List<ApplicationButtonProfile>? profiles);
}

public abstract class RemoteDefinitionBase : IRemoteDefinition
{
    public abstract RemoteModelType ModelType { get; }
    public abstract string IllustrationResourcePath { get; }
    public abstract string MappingDeviceNoteKey { get; }
    public virtual string? MappingNoticeKey => null;

    public virtual IReadOnlyList<ushort> VendorIds => [];
    public virtual IReadOnlyList<ushort> ProductIds => [];
    public virtual IReadOnlyList<string> HidPathKeywords => [];

    protected abstract string UsageGuideTitleKey { get; }
    protected abstract IReadOnlyList<string> UsageGuideStepKeys { get; }
    protected virtual string? HandsFreeGuideStepKey => null;

    private static readonly IReadOnlyDictionary<RemoteButton, NativeKeyPolicy> EmptyNativeKeys =
        new Dictionary<RemoteButton, NativeKeyPolicy>();

    public abstract RemoteCapabilities Capabilities { get; }
    public abstract RemoteMappingCanvasSpec MappingCanvas { get; }
    public abstract RemoteCommonPhraseLayout CommonPhraseLayout { get; }
    public virtual IReadOnlyDictionary<RemoteButton, NativeKeyPolicy> NativeKeys => EmptyNativeKeys;
    public virtual HidHookNonManagedSpec HookNonManaged => HidHookNonManagedSpec.Empty;

    public abstract string GetDisplayName();

    public RemoteUsageGuide GetUsageGuide(G9N9NVoiceButtonMode mode = G9N9NVoiceButtonMode.SmartToggle)
    {
        IEnumerable<string> steps = UsageGuideStepKeys;
        if (mode == G9N9NVoiceButtonMode.SmartToggle && HandsFreeGuideStepKey is { } handsFree)
            steps = steps.Append(handsFree);
        return new(AppLocalization.Get(UsageGuideTitleKey), steps.Select(AppLocalization.Get).ToArray());
    }

    public string GetMappingDeviceNote() => AppLocalization.Get(MappingDeviceNoteKey);

    public string? GetMappingNotice() =>
        string.IsNullOrEmpty(MappingNoticeKey) ? null : AppLocalization.Get(MappingNoticeKey);

    public virtual bool MatchesBluetoothName(string? name) => false;
    public virtual bool MatchesPnpId(ushort vendorId, ushort productId) => false;
    public virtual bool MatchesDisModelNumber(string? modelNumber) => false;
    public virtual bool CanRefineModelTypeFrom(RemoteModelType currentModel) => false;

    public virtual bool MatchesHidPathByPidOrKeyword(string upperDevicePath)
    {
        if (string.IsNullOrEmpty(upperDevicePath)) return false;

        foreach (ushort pid in ProductIds)
        {
            string pidHex = pid.ToString("X4");
            if (upperDevicePath.Contains($"PID_{pidHex}", StringComparison.Ordinal) ||
                upperDevicePath.Contains($"PID&{pidHex}", StringComparison.Ordinal))
            {
                return true;
            }
        }

        foreach (string keyword in HidPathKeywords)
        {
            if (upperDevicePath.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public virtual bool MatchesHidPathByVendor(string upperDevicePath)
    {
        if (string.IsNullOrEmpty(upperDevicePath)) return false;

        foreach (ushort vid in VendorIds)
        {
            string vidHex = vid.ToString("X4");
            if (upperDevicePath.Contains($"VID_{vidHex}", StringComparison.Ordinal) ||
                upperDevicePath.Contains($"VID&0002{vidHex}", StringComparison.Ordinal) ||
                upperDevicePath.Contains($"VID&01{vidHex}", StringComparison.Ordinal) ||
                upperDevicePath.Contains($"VID&02{vidHex}", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public bool MatchesHidDevicePath(string upperDevicePath) =>
        MatchesHidPathByPidOrKeyword(upperDevicePath) || MatchesHidPathByVendor(upperDevicePath);

    public virtual bool TryMapConsumerUsage(ushort usage, out RemoteButton button) =>
        G9N9NProtocol.TryMapConsumerUsage(usage, ModelType, out button);

    public abstract RemoteHidDecodeResult DecodeHidReport(ReadOnlySpan<byte> report);

    public virtual bool ShouldLogRawDiagnosticReport(ReadOnlySpan<byte> report) => !report.IsEmpty;

    public virtual bool IsSpecialVoiceSearchHidReport(ReadOnlySpan<byte> report) => false;

    public abstract List<ButtonMapping> CreateDefaultMappings();

    public virtual List<ApplicationButtonProfile> CreateDefaultApplicationProfiles() => [];

    public virtual bool TryMigrateMappingsOnRefinement(
        RemoteModelType previousModel,
        List<ButtonMapping>? existingMappings,
        out List<ButtonMapping>? replacementMappings)
    {
        replacementMappings = null;
        return false;
    }

    public virtual void MigrateApplicationProfileOverridesOnRefinement(
        RemoteModelType previousModel,
        List<ApplicationButtonProfile>? profiles)
    {
    }

    protected static void RenameApplicationOverrideButton(
        List<ApplicationButtonProfile>? profiles,
        RemoteButton fromButton,
        RemoteButton toButton)
    {
        if (profiles == null || profiles.Count == 0) return;
        foreach (var profile in profiles)
        {
            var source = profile.Overrides.FirstOrDefault(m => m.Button == fromButton);
            if (source == null) continue;

            bool hasExplicitTarget = profile.Overrides.Any(m =>
                m.Button == toButton &&
                (m.SingleClick != null || m.DoubleClick != null || m.LongPress != null));
            if (hasExplicitTarget) continue;

            profile.Overrides.RemoveAll(m => m.Button == toButton);
            source.Button = toButton;
        }
    }

    protected static void AddDefaultMapping(
        List<ButtonMapping> list,
        RemoteButton button,
        ButtonAction singleAction,
        ButtonAction? longPressOverride = null,
        ButtonAction? doubleClickOverride = null)
    {
        bool repeats = singleAction is not (ButtonAction.Disabled or ButtonAction.DirectPassthrough) &&
            button is RemoteButton.Up or RemoteButton.Down or RemoteButton.Left or RemoteButton.Right or
                RemoteButton.Power or RemoteButton.VolumeUp or RemoteButton.VolumeDown;
        var longPress = longPressOverride ?? (repeats ? ButtonAction.RepeatSingleClick : ButtonAction.Disabled);
        var doubleClick = doubleClickOverride ?? ButtonAction.Disabled;
        list.Add(new ButtonMapping
        {
            Button = button,
            SingleClick = new ConfiguredButtonAction { Action = singleAction },
            DoubleClick = new ConfiguredButtonAction { Action = doubleClick },
            LongPress = new ConfiguredButtonAction { Action = longPress }
        });
    }
}
