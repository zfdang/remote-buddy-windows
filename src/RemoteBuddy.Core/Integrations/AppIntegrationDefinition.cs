// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Integrations;

public enum ComposerControlKind
{
    Edit,
    ComboBox,
    Document,
    Custom
}

public enum ComposerAdjacentButtonMode
{
    None,
    AnyComposerButton,
    VoiceAndSendButtons
}

public sealed record AppLaunchTarget(
    IReadOnlyList<string> ProcessNames,
    IReadOnlyList<string> ExecutableNames,
    IReadOnlyList<string> CandidatePaths,
    IReadOnlyList<string>? StartMenuKeywords = null);

public sealed record AppLaunchSpec(
    IReadOnlyList<string> ProcessNames,
    IReadOnlyList<string> ExecutableNames,
    IReadOnlyList<string> CandidatePaths,
    IReadOnlyList<string>? StartMenuKeywords = null,
    IReadOnlyList<AppLaunchTarget>? LaunchPriorityTargets = null)
{
    public IReadOnlyList<AppLaunchTarget> GetEffectiveLaunchTargets() =>
        LaunchPriorityTargets is { Count: > 0 }
            ? LaunchPriorityTargets
            : [new AppLaunchTarget(ProcessNames, ExecutableNames, CandidatePaths, StartMenuKeywords)];
}

public sealed record ComposerCoordinateFallback(
    double HorizontalRatio,
    double VerticalRatio,
    double MinimumWindowWidth,
    double MinimumWindowHeight,
    double MaximumBottomInset)
{
    public bool TryComputeFocusPoint(
        int winLeft,
        int winTop,
        int winRight,
        int winBottom,
        double dpiScale,
        out int x,
        out int y)
    {
        x = 0;
        y = 0;
        if (!double.IsFinite(HorizontalRatio) ||
            !double.IsFinite(VerticalRatio) ||
            !double.IsFinite(MinimumWindowWidth) ||
            !double.IsFinite(MinimumWindowHeight) ||
            !double.IsFinite(MaximumBottomInset))
        {
            return false;
        }

        double scale = double.IsFinite(dpiScale) && dpiScale > 0 ? dpiScale : 1.0;
        int winWidth = winRight - winLeft;
        int winHeight = winBottom - winTop;
        if (winWidth <= 4 || winHeight <= 4 ||
            winWidth < MinimumWindowWidth * scale ||
            winHeight < MinimumWindowHeight * scale)
        {
            return false;
        }

        double clampedH = Math.Clamp(HorizontalRatio, 0.0, 1.0);
        double clampedV = Math.Clamp(VerticalRatio, 0.0, 1.0);
        double bottomInset = Math.Min(winHeight * (1.0 - clampedV), MaximumBottomInset * scale);
        int rawX = winLeft + (int)Math.Round(winWidth * clampedH);
        int rawY = winBottom - (int)Math.Round(bottomInset);

        x = Math.Clamp(rawX, winLeft + 2, winRight - 2);
        y = Math.Clamp(rawY, winTop + 2, winBottom - 2);
        return true;
    }
}

public sealed record ComposerFocusProfile
{
    public IReadOnlyList<ComposerControlKind> ScanControlKinds { get; init; } =
    [
        ComposerControlKind.Edit,
        ComposerControlKind.ComboBox,
        ComposerControlKind.Custom,
        ComposerControlKind.Document
    ];

    public IReadOnlyList<string> AutomationIds { get; init; } = [];
    public IReadOnlyList<string> ExactLabels { get; init; } = [];
    public IReadOnlyList<string> LabelPrefixes { get; init; } = [];
    public ComposerAdjacentButtonMode AdjacentButtonMode { get; init; } = ComposerAdjacentButtonMode.None;
    public bool AllowLowerHalfWideFallback { get; init; }
    public IReadOnlyList<ComposerControlKind> FallbackControlKinds { get; init; } = [ComposerControlKind.Edit];
    public bool PreferStructuralEditRanking { get; init; }
    public ComposerCoordinateFallback? CoordinateFallback { get; init; }

    public static ComposerFocusProfile Generic { get; } = new();
}

/// <summary>
/// Self-contained descriptor for a supported application integration, uniting
/// UI metadata, process/launch definitions, and composer focus rules.
/// </summary>
public abstract class AppIntegrationDefinition
{
    public abstract string Id { get; }
    public abstract PresetApplication PresetApplication { get; }
    public virtual string? DisplayNameKey => null;
    public virtual string? LiteralDisplayName => null;
    public abstract string DetailKey { get; }
    public abstract AppLaunchSpec Launch { get; }
    public abstract ComposerFocusProfile Focus { get; }
    public virtual AppNativeVoicePreset? DefaultNativeVoice => null;

    public string GetDisplayName() =>
        DisplayNameKey != null ? AppLocalization.Get(DisplayNameKey) : (LiteralDisplayName ?? Id);

    public string GetDetail() => AppLocalization.Get(DetailKey);

    public int ScoreComposer(string automationId, string name) =>
        AppIntegrationCatalog.ScoreComposer(Focus, automationId, name);

    public bool MatchesAdjacentButtons(IEnumerable<string> buttonNames) =>
        AppIntegrationCatalog.MatchesAdjacentButtons(Focus.AdjacentButtonMode, buttonNames);
}
