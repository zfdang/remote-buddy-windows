// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json.Serialization;
using RemoteBuddy.Core.InputTools;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Remotes;

namespace RemoteBuddy.Core.Models;

/// <summary>
/// A verified voice integration mode saved from the setup wizard.
/// </summary>
public sealed class VoiceInputMode : IEquatable<VoiceInputMode>
{
    public TargetInputTool Tool { get; set; } = TargetInputTool.WeChatInput;
    public VoiceTriggerMode TriggerMode { get; set; } = VoiceTriggerMode.HoldToTalk;
    public string Shortcut { get; set; } = InputToolConfig.DefaultWeChatShortcut;
    public string Name { get; set; } = string.Empty;

    [JsonIgnore]
    public bool IsValid =>
        Enum.IsDefined(Tool) &&
        Enum.IsDefined(TriggerMode) &&
        !string.IsNullOrWhiteSpace(Shortcut);

    public static string DefaultName(TargetInputTool tool, string? shortcut)
    {
        string toolTitle = VoiceInputToolCatalog.Get(tool).GetCardTitle();
        string shortcutLabel = string.IsNullOrWhiteSpace(shortcut)
            ? AppLocalization.Get("Common_Unconfigured")
            : shortcut.Trim();
        return $"{toolTitle} · {shortcutLabel}";
    }

    [JsonIgnore]
    public string DisplayName => string.IsNullOrEmpty(Name) ? DefaultName(Tool, Shortcut) : Name;

    public VoiceInputMode Clone() => new()
    {
        Tool = Tool,
        TriggerMode = TriggerMode,
        Shortcut = Shortcut,
        Name = Name
    };

    public bool Equals(VoiceInputMode? other) =>
        other is not null &&
        Tool == other.Tool &&
        TriggerMode == other.TriggerMode &&
        string.Equals(Shortcut, other.Shortcut, StringComparison.Ordinal) &&
        string.Equals(Name, other.Name, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as VoiceInputMode);

    public override int GetHashCode() => HashCode.Combine(Tool, TriggerMode, Shortcut, Name);
}

public sealed record VoiceModeShortcut(
    ApplicationButtonProfile? Profile,
    RemoteButton Button,
    ButtonTrigger Trigger,
    ButtonAction Action,
    int? VoiceModeIndex)
{
    public string ScopeTitle
    {
        get
        {
            if (Profile == null) return AppLocalization.Get("Mapping_AppScope_All");
            string name = Path.GetFileNameWithoutExtension(Profile.ExecutablePath);
            return string.IsNullOrWhiteSpace(name)
                ? (Profile.PackageFamilyName ?? Profile.ExecutablePath)
                : name;
        }
    }

    public string DisplayLabel =>
        $"{RemoteButtonMetadata.GetDisplayName(Button)} · {GetTriggerDisplayName(Trigger)}";

    public string GetTargetTitle(VoiceInputModes modes)
    {
        if (Action == ButtonAction.CycleVoiceInputMode)
            return AppLocalization.Get("VoiceMode_Shortcuts_Cycle");
        if (VoiceModeIndex is not int index || index < 0 || index >= VoiceInputModes.Limit)
            return ButtonActionCatalog.GetDisplayName(ButtonAction.SelectVoiceMode);
        if (index < modes.Entries.Count)
            return modes.Entries[index].DisplayName;
        return ButtonActionCatalog.VoiceModeSummary(index, modes);
    }

    private static string GetTriggerDisplayName(ButtonTrigger trigger) => trigger switch
    {
        ButtonTrigger.SingleClick => AppLocalization.Get("Trigger_Single"),
        ButtonTrigger.DoubleClick => AppLocalization.Get("Trigger_Double"),
        ButtonTrigger.LongPress => AppLocalization.Get("Trigger_Long"),
        _ => trigger.ToString()
    };
}

/// <summary>
/// Committed list of up to <see cref="Limit"/> verified voice integration modes.
/// </summary>
public sealed class VoiceInputModes : IEquatable<VoiceInputModes>
{
    public const int Limit = 5;

    public List<VoiceInputMode> Entries { get; set; } = [];
    public int ActiveIndex { get; set; }

    [JsonIgnore]
    public VoiceInputMode? Active =>
        Entries.Count > 0 && ActiveIndex >= 0 && ActiveIndex < Entries.Count
            ? Entries[ActiveIndex]
            : null;

    [JsonIgnore]
    public bool CanAdd => Entries.Count < Limit;

    public bool Save(VoiceInputMode mode, int index)
    {
        if (mode is null || !mode.IsValid) return false;
        var normalized = new VoiceInputMode
        {
            Tool = mode.Tool,
            TriggerMode = mode.TriggerMode,
            Shortcut = mode.Shortcut.Trim(),
            Name = RemoteDeviceNamePolicy.NormalizeAlias(mode.Name) ?? string.Empty
        };

        if (index >= 0 && index < Entries.Count)
        {
            Entries[index] = normalized;
            return true;
        }

        if (index == Entries.Count && CanAdd)
        {
            Entries.Add(normalized);
            return true;
        }

        return false;
    }

    public bool Select(int index)
    {
        if (index < 0 || index >= Entries.Count) return false;
        ActiveIndex = index;
        return true;
    }

    public bool RemoveAt(int index)
    {
        if (Entries.Count <= 1 || index < 0 || index >= Entries.Count) return false;
        Entries.RemoveAt(index);
        if (index < ActiveIndex) ActiveIndex--;
        if (ActiveIndex < 0 || ActiveIndex >= Entries.Count) ActiveIndex = 0;
        return true;
    }

    public bool RenameAt(int index, string? rawName)
    {
        if (index < 0 || index >= Entries.Count) return false;
        var entry = Entries[index];
        string? normalized = RemoteDeviceNamePolicy.NormalizeAlias(rawName);
        if (string.Equals(normalized, VoiceInputMode.DefaultName(entry.Tool, entry.Shortcut), StringComparison.Ordinal))
        {
            normalized = null;
        }
        entry.Name = normalized ?? string.Empty;
        return true;
    }

    public void Sanitize()
    {
        var original = Entries ?? [];
        int selected = ActiveIndex;
        Entries = [];
        ActiveIndex = 0;
        for (int i = 0; i < original.Count && CanAdd; i++)
        {
            if (Save(original[i], Entries.Count) && i == selected)
                ActiveIndex = Entries.Count - 1;
        }
    }

    public VoiceInputModes Clone() => new()
    {
        Entries = (Entries ?? []).Select(entry => entry.Clone()).ToList(),
        ActiveIndex = ActiveIndex
    };

    public bool Equals(VoiceInputModes? other)
    {
        if (other is null || ActiveIndex != other.ActiveIndex || Entries.Count != other.Entries.Count)
            return false;
        for (int i = 0; i < Entries.Count; i++)
        {
            if (!Entries[i].Equals(other.Entries[i])) return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => Equals(obj as VoiceInputModes);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(ActiveIndex);
        foreach (var entry in Entries)
        {
            hash.Add(entry);
        }
        return hash.ToHashCode();
    }
}
