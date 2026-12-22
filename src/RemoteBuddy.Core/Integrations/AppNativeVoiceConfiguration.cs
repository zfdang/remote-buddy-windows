// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json.Serialization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Integrations;

public enum AppFocusMode
{
    Off,
    BuiltIn,
    Custom
}

public enum AppNativeVoiceGestureMode
{
    Toggle,
    Hold
}

public sealed record AppNativeVoicePreset(string Shortcut, AppNativeVoiceGestureMode GestureMode);

public sealed class AppNativeVoiceConfiguration : IEquatable<AppNativeVoiceConfiguration>
{
    public bool IsEnabled { get; set; }
    public string? Shortcut { get; set; }
    public AppNativeVoiceGestureMode GestureMode { get; set; } = AppNativeVoiceGestureMode.Toggle;

    [JsonIgnore]
    public bool HasValidShortcut => ShortcutKeyParser.IsValid(Shortcut);

    [JsonIgnore]
    public bool IsActive => IsEnabled && HasValidShortcut;

    [JsonIgnore]
    public bool UsesToggleShortcut => IsActive && GestureMode == AppNativeVoiceGestureMode.Toggle;

    [JsonIgnore]
    public bool UsesHoldShortcut => IsActive && GestureMode == AppNativeVoiceGestureMode.Hold;

    [JsonIgnore]
    public VoiceTriggerMode RuntimeTriggerMode => GestureMode == AppNativeVoiceGestureMode.Hold
        ? VoiceTriggerMode.HoldToTalk
        : VoiceTriggerMode.ClickToToggle;

    public static AppNativeVoiceConfiguration DefaultFor(AppNativeVoicePreset? preset) => new()
    {
        IsEnabled = false,
        Shortcut = preset?.Shortcut,
        GestureMode = preset?.GestureMode ?? AppNativeVoiceGestureMode.Toggle
    };

    public AppNativeVoiceConfiguration NormalizedForPersistence()
    {
        string? trimmed = string.IsNullOrWhiteSpace(Shortcut) ? null : Shortcut.Trim();
        string? validShortcut = trimmed != null && ShortcutKeyParser.IsValid(trimmed) ? trimmed : null;
        var gesture = Enum.IsDefined(GestureMode) ? GestureMode : AppNativeVoiceGestureMode.Toggle;
        return new AppNativeVoiceConfiguration
        {
            IsEnabled = IsEnabled && validShortcut != null,
            Shortcut = validShortcut,
            GestureMode = gesture
        };
    }

    public AppNativeVoiceConfiguration Clone() => new()
    {
        IsEnabled = IsEnabled,
        Shortcut = Shortcut,
        GestureMode = GestureMode
    };

    public bool Equals(AppNativeVoiceConfiguration? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;

        string? left = string.IsNullOrWhiteSpace(Shortcut) ? null : Shortcut.Trim();
        string? right = string.IsNullOrWhiteSpace(other.Shortcut) ? null : other.Shortcut.Trim();
        return IsEnabled == other.IsEnabled &&
               GestureMode == other.GestureMode &&
               string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }

    public override bool Equals(object? obj) => obj is AppNativeVoiceConfiguration other && Equals(other);

    public override int GetHashCode()
    {
        string? normalizedShortcut = string.IsNullOrWhiteSpace(Shortcut) ? null : Shortcut.Trim();
        return HashCode.Combine(
            IsEnabled,
            GestureMode,
            normalizedShortcut != null ? StringComparer.OrdinalIgnoreCase.GetHashCode(normalizedShortcut) : 0);
    }
}

public sealed record ResolvedVoiceTarget(
    bool IsAppNative,
    string? EntryId,
    string? IntegrationName,
    string Shortcut,
    VoiceTriggerMode TriggerMode,
    TargetInputTool Tool,
    bool UsesUsbIp,
    nint PinnedWindow = 0,
    uint PinnedProcessId = 0)
{
    public bool UsesTapMode => TriggerMode == VoiceTriggerMode.ClickToToggle;
    public bool UsesHoldMode => TriggerMode == VoiceTriggerMode.HoldToTalk;

    public string DiagnosticDescription => IsAppNative
        ? $"app_native(app={IntegrationName ?? EntryId ?? "unknown"},trigger='{Shortcut}',gesture={(UsesTapMode ? "toggle" : "hold")})"
        : $"global(tool={Tool},mode={TriggerMode},shortcut='{Shortcut}')";
}

/// <summary>
/// Persisted per-catalog-app configuration override (focus mode, optional recorded custom focus,
/// and native voice settings). Absence of an entry means <see cref="DefaultFor"/>.
/// </summary>
public sealed class CatalogApplicationIntegrationConfig : IEquatable<CatalogApplicationIntegrationConfig>
{
    public AppFocusMode FocusMode { get; set; } = AppFocusMode.BuiltIn;
    public CustomIntegrationInputTarget? CustomFocusTarget { get; set; }
    public AppNativeVoiceConfiguration NativeVoice { get; set; } = new();

    public static CatalogApplicationIntegrationConfig DefaultFor(AppIntegrationDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return new CatalogApplicationIntegrationConfig
        {
            FocusMode = AppFocusMode.BuiltIn,
            CustomFocusTarget = null,
            NativeVoice = AppNativeVoiceConfiguration.DefaultFor(definition.DefaultNativeVoice)
        };
    }

    public CatalogApplicationIntegrationConfig NormalizedForPersistence() => new()
    {
        FocusMode = Enum.IsDefined(FocusMode) ? FocusMode : AppFocusMode.BuiltIn,
        CustomFocusTarget = CustomFocusTarget?.IsValid == true ? CustomFocusTarget.Clone() : null,
        NativeVoice = (NativeVoice ?? new AppNativeVoiceConfiguration()).NormalizedForPersistence()
    };

    public CatalogApplicationIntegrationConfig Clone() => new()
    {
        FocusMode = FocusMode,
        CustomFocusTarget = CustomFocusTarget?.Clone(),
        NativeVoice = (NativeVoice ?? new AppNativeVoiceConfiguration()).Clone()
    };

    public bool Equals(CatalogApplicationIntegrationConfig? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;
        return FocusMode == other.FocusMode &&
               CustomTargetsEqual(CustomFocusTarget, other.CustomFocusTarget) &&
               Equals(NativeVoice ?? new AppNativeVoiceConfiguration(), other.NativeVoice ?? new AppNativeVoiceConfiguration());
    }

    public override bool Equals(object? obj) => obj is CatalogApplicationIntegrationConfig other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(
        FocusMode,
        CustomFocusTarget?.Kind,
        CustomFocusTarget?.CapturedAtUtc,
        NativeVoice ?? new AppNativeVoiceConfiguration());

    private static bool CustomTargetsEqual(CustomIntegrationInputTarget? left, CustomIntegrationInputTarget? right)
    {
        if (left is null && right is null) return true;
        if (left is null || right is null) return false;
        if (left.Kind != right.Kind || left.CapturedAtUtc != right.CapturedAtUtc) return false;
        if (!string.Equals(
                CustomApplicationIntegrationPolicy.NormalizeProcessName(left.TargetProcessName),
                CustomApplicationIntegrationPolicy.NormalizeProcessName(right.TargetProcessName),
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        bool uiaEqual = (left.UiAutomation, right.UiAutomation) switch
        {
            (null, null) => true,
            (not null, not null) =>
                left.UiAutomation.ControlType == right.UiAutomation.ControlType &&
                string.Equals(left.UiAutomation.LocalizedControlType, right.UiAutomation.LocalizedControlType, StringComparison.Ordinal) &&
                string.Equals(left.UiAutomation.AutomationId, right.UiAutomation.AutomationId, StringComparison.Ordinal) &&
                string.Equals(left.UiAutomation.Name, right.UiAutomation.Name, StringComparison.Ordinal) &&
                string.Equals(left.UiAutomation.HelpText, right.UiAutomation.HelpText, StringComparison.Ordinal) &&
                string.Equals(left.UiAutomation.ClassName, right.UiAutomation.ClassName, StringComparison.Ordinal) &&
                string.Equals(left.UiAutomation.AriaRole, right.UiAutomation.AriaRole, StringComparison.Ordinal) &&
                string.Equals(left.UiAutomation.Context, right.UiAutomation.Context, StringComparison.Ordinal) &&
                (left.UiAutomation.AncestorControlTypes ?? []).SequenceEqual(right.UiAutomation.AncestorControlTypes ?? []) &&
                Equals(left.UiAutomation.NormalizedFrame, right.UiAutomation.NormalizedFrame),
            _ => false
        };
        if (!uiaEqual) return false;

        return (left.Coordinate, right.Coordinate) switch
        {
            (null, null) => true,
            (not null, not null) =>
                left.Coordinate.HorizontalRatio.Equals(right.Coordinate.HorizontalRatio) &&
                left.Coordinate.VerticalRatio.Equals(right.Coordinate.VerticalRatio) &&
                left.Coordinate.BottomInset.Equals(right.Coordinate.BottomInset) &&
                left.Coordinate.MinimumWindowWidth.Equals(right.Coordinate.MinimumWindowWidth) &&
                left.Coordinate.MinimumWindowHeight.Equals(right.Coordinate.MinimumWindowHeight),
            _ => false
        };
    }
}

public sealed record ResolvedFocusTarget(
    string IntegrationId,
    string DisplayName,
    bool IsCustom,
    CustomIntegrationInputTarget? CustomTarget = null);

/// <summary>
/// Unified runtime/UI model representing a single app entry in App Integrations,
/// whether it ships with built-in catalog metadata or was added by the user.
/// </summary>
public sealed record AppIntegrationEntry(
    string Id,
    AppIntegrationDefinition? CatalogDefinition,
    CustomApplicationIntegration? UserIntegration,
    string DisplayName,
    string? BuiltInFocusDetailKey,
    AppNativeVoicePreset? DefaultNativeVoicePreset,
    AppFocusMode FocusMode,
    CustomIntegrationInputTarget? CustomFocusTarget,
    AppNativeVoiceConfiguration NativeVoice)
{
    public const string CatalogIdPrefix = "catalog:";
    public const string UserIdPrefix = "user:";

    public static string CatalogId(string catalogId) => $"{CatalogIdPrefix}{catalogId}";
    public static string UserId(string userId) => $"{UserIdPrefix}{userId}";

    public bool HasBuiltInFocus => CatalogDefinition != null;
    public bool IsRemovable => CatalogDefinition == null;

    public bool IsFocusActive => FocusMode switch
    {
        AppFocusMode.Off => false,
        AppFocusMode.BuiltIn => HasBuiltInFocus,
        AppFocusMode.Custom => CustomFocusTarget?.IsValid == true,
        _ => false
    };

    public bool IsNativeVoiceActive => NativeVoice.IsActive;
    public bool IsActive => IsFocusActive || IsNativeVoiceActive;

    public bool MatchesApplication(string? processName, string? executablePath, string? packageFamilyName)
    {
        if (CatalogDefinition != null)
        {
            var matched = CustomApplicationIntegrationPolicy.FindMatchingBuiltIn(processName, executablePath);
            return matched != null &&
                   string.Equals(matched.Id, CatalogDefinition.Id, StringComparison.OrdinalIgnoreCase);
        }

        return UserIntegration?.MatchesApplication(processName, executablePath, packageFamilyName) == true;
    }

    public static List<AppIntegrationEntry> Sort(IEnumerable<AppIntegrationEntry> entries)
    {
        return entries
            .OrderBy(e => e.DisplayName.All(char.IsAscii) ? 1 : 0)
            .ThenBy(e => e.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Id, StringComparer.Ordinal)
            .ToList();
    }
}
