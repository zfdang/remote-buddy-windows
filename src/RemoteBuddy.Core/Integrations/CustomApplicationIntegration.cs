// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json.Serialization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Integrations;

public enum CustomIntegrationTargetKind
{
    UiAutomation = 0,
    WindowCoordinate = 1
}

public sealed record NormalizedAccessibilityFrame(double X, double Y, double Width, double Height)
{
    [JsonIgnore]
    public bool IsValid =>
        double.IsFinite(X) &&
        double.IsFinite(Y) &&
        double.IsFinite(Width) &&
        double.IsFinite(Height) &&
        Width > 0 &&
        Height > 0;

    public double ManhattanDistance(NormalizedAccessibilityFrame other) =>
        Math.Abs(X - other.X) +
        Math.Abs(Y - other.Y) +
        Math.Abs(Width - other.Width) +
        Math.Abs(Height - other.Height);

    public static NormalizedAccessibilityFrame? TryFromBounds(
        int elemLeft, int elemTop, int elemRight, int elemBottom,
        int winLeft, int winTop, int winRight, int winBottom)
    {
        int winWidth = winRight - winLeft;
        int winHeight = winBottom - winTop;
        int elemWidth = elemRight - elemLeft;
        int elemHeight = elemBottom - elemTop;
        if (winWidth <= 0 || winHeight <= 0 || elemWidth <= 0 || elemHeight <= 0)
            return null;

        return new NormalizedAccessibilityFrame(
            Math.Clamp((elemLeft - winLeft) / (double)winWidth, 0.0, 1.0),
            Math.Clamp((elemTop - winTop) / (double)winHeight, 0.0, 1.0),
            Math.Clamp(elemWidth / (double)winWidth, 0.0, 1.0),
            Math.Clamp(elemHeight / (double)winHeight, 0.0, 1.0));
    }
}

public sealed class CustomIntegrationUiaTarget
{
    public int ControlType { get; set; }
    public string? LocalizedControlType { get; set; }
    public string? AutomationId { get; set; }
    public string? Name { get; set; }
    public string? HelpText { get; set; }
    public string? ClassName { get; set; }
    public string? AriaRole { get; set; }
    public string? Context { get; set; }
    public List<int> AncestorControlTypes { get; set; } = new();
    public NormalizedAccessibilityFrame? NormalizedFrame { get; set; }

    [JsonIgnore]
    public bool HasOwnSemanticFingerprint =>
        !string.IsNullOrEmpty(AppIntegrationCatalog.Normalize(AutomationId ?? string.Empty)) ||
        !string.IsNullOrEmpty(AppIntegrationCatalog.Normalize(HelpText ?? string.Empty)) ||
        !string.IsNullOrEmpty(AppIntegrationCatalog.Normalize(Name ?? string.Empty)) ||
        !string.IsNullOrWhiteSpace(ClassName) ||
        !string.IsNullOrWhiteSpace(AriaRole);

    [JsonIgnore]
    public string SummaryLabel
    {
        get
        {
            string? raw = FirstNonEmpty(Name, HelpText, AutomationId, AriaRole, ClassName, LocalizedControlType);
            if (string.IsNullOrWhiteSpace(raw))
                return $"ControlType {ControlType}";

            string trimmed = raw.Trim();
            return trimmed.Length <= 36 ? trimmed : trimmed[..35] + "…";
        }
    }

    public CustomIntegrationUiaTarget Clone() => new()
    {
        ControlType = ControlType,
        LocalizedControlType = LocalizedControlType,
        AutomationId = AutomationId,
        Name = Name,
        HelpText = HelpText,
        ClassName = ClassName,
        AriaRole = AriaRole,
        Context = Context,
        AncestorControlTypes = AncestorControlTypes != null ? new List<int>(AncestorControlTypes) : new(),
        NormalizedFrame = NormalizedFrame is { IsValid: true } f ? f : null
    };

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (string? value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }
        return null;
    }
}

public sealed class CustomIntegrationCoordinateTarget
{
    public double HorizontalRatio { get; set; }
    public double VerticalRatio { get; set; }
    public double BottomInset { get; set; }
    public double MinimumWindowWidth { get; set; } = 120;
    public double MinimumWindowHeight { get; set; } = 120;

    [JsonIgnore]
    public bool IsValid =>
        double.IsFinite(HorizontalRatio) &&
        double.IsFinite(VerticalRatio) &&
        double.IsFinite(BottomInset) &&
        double.IsFinite(MinimumWindowWidth) &&
        double.IsFinite(MinimumWindowHeight);

    public static CustomIntegrationCoordinateTarget? FromClick(
        int clickX, int clickY,
        int winLeft, int winTop, int winRight, int winBottom)
    {
        int winWidth = winRight - winLeft;
        int winHeight = winBottom - winTop;
        if (winWidth <= 0 || winHeight <= 0)
            return null;

        double hRatio = Math.Clamp((clickX - winLeft) / (double)winWidth, 0.0, 1.0);
        double vRatio = Math.Clamp((clickY - winTop) / (double)winHeight, 0.0, 1.0);
        double bottomInset = Math.Max(0.0, winBottom - clickY);

        return new CustomIntegrationCoordinateTarget
        {
            HorizontalRatio = hRatio,
            VerticalRatio = vRatio,
            BottomInset = bottomInset,
            MinimumWindowWidth = Math.Max(120.0, Math.Min(winWidth * 0.5, 320.0)),
            MinimumWindowHeight = Math.Max(120.0, Math.Min(winHeight * 0.5, 240.0))
        };
    }

    public bool TryComputeFocusPoint(
        int winLeft, int winTop, int winRight, int winBottom,
        out int x, out int y)
    {
        x = 0;
        y = 0;
        if (!IsValid)
            return false;

        int winWidth = winRight - winLeft;
        int winHeight = winBottom - winTop;
        if (winWidth < MinimumWindowWidth || winHeight < MinimumWindowHeight || winWidth <= 4 || winHeight <= 4)
            return false;

        double clampedH = Math.Clamp(HorizontalRatio, 0.0, 1.0);
        double clampedV = Math.Clamp(VerticalRatio, 0.0, 1.0);

        int rawX = winLeft + (int)Math.Round(winWidth * clampedH);
        int rawY;
        if (clampedV >= 0.65 && BottomInset > 0)
        {
            double inset = Math.Min(winHeight * (1.0 - clampedV), BottomInset);
            rawY = winBottom - (int)Math.Round(inset);
        }
        else
        {
            rawY = winTop + (int)Math.Round(winHeight * clampedV);
        }

        x = Math.Clamp(rawX, winLeft + 2, winRight - 2);
        y = Math.Clamp(rawY, winTop + 2, winBottom - 2);
        return true;
    }

    public CustomIntegrationCoordinateTarget Clone() => new()
    {
        HorizontalRatio = HorizontalRatio,
        VerticalRatio = VerticalRatio,
        BottomInset = BottomInset,
        MinimumWindowWidth = MinimumWindowWidth,
        MinimumWindowHeight = MinimumWindowHeight
    };
}

public sealed class CustomIntegrationInputTarget
{
    public CustomIntegrationTargetKind Kind { get; set; }
    public CustomIntegrationUiaTarget? UiAutomation { get; set; }
    public CustomIntegrationCoordinateTarget? Coordinate { get; set; }
    public DateTimeOffset CapturedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    [JsonIgnore]
    public bool IsValid => Kind switch
    {
        CustomIntegrationTargetKind.UiAutomation => UiAutomation != null,
        CustomIntegrationTargetKind.WindowCoordinate => Coordinate is { IsValid: true },
        _ => false
    };

    public CustomIntegrationInputTarget Clone() => new()
    {
        Kind = Kind,
        UiAutomation = UiAutomation?.Clone(),
        Coordinate = Coordinate is { IsValid: true } c ? c.Clone() : null,
        CapturedAtUtc = CapturedAtUtc
    };
}

public sealed class CustomApplicationIntegration
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DisplayName { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public string? ExecutablePath { get; set; }
    public string? PackageFamilyName { get; set; }
    public string? ApplicationUserModelId { get; set; }
    public bool IsEnabled { get; set; }
    public CustomIntegrationInputTarget? Target { get; set; }

    [JsonIgnore]
    public bool HasTarget => Target?.IsValid == true;

    [JsonIgnore]
    public bool IsActive => IsEnabled && HasTarget;

    public bool MatchesApplication(string? processName, string? executablePath, string? packageFamilyName)
    {
        if (!string.IsNullOrWhiteSpace(PackageFamilyName) &&
            !string.IsNullOrWhiteSpace(packageFamilyName))
        {
            return string.Equals(PackageFamilyName.Trim(), packageFamilyName.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(ExecutablePath) &&
            !string.IsNullOrWhiteSpace(executablePath) &&
            string.Equals(ExecutablePath.Trim(), executablePath.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string ownProcess = CustomApplicationIntegrationPolicy.NormalizeProcessName(ProcessName);
        if (string.IsNullOrEmpty(ownProcess) && !string.IsNullOrWhiteSpace(ExecutablePath))
            ownProcess = CustomApplicationIntegrationPolicy.NormalizeProcessName(Path.GetFileNameWithoutExtension(ExecutablePath));

        string candidateProcess = CustomApplicationIntegrationPolicy.NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(candidateProcess) && !string.IsNullOrWhiteSpace(executablePath))
            candidateProcess = CustomApplicationIntegrationPolicy.NormalizeProcessName(Path.GetFileNameWithoutExtension(executablePath));

        return !string.IsNullOrEmpty(ownProcess) &&
               !string.IsNullOrEmpty(candidateProcess) &&
               string.Equals(ownProcess, candidateProcess, StringComparison.OrdinalIgnoreCase);
    }

    public CustomApplicationProfile ToApplicationProfile() => new()
    {
        Id = Id,
        DisplayName = DisplayName,
        ExecutablePath = ExecutablePath ?? string.Empty,
        ApplicationUserModelId = ApplicationUserModelId
    };

    public CustomApplicationIntegration Clone() => new()
    {
        Id = Id,
        DisplayName = DisplayName,
        ProcessName = ProcessName,
        ExecutablePath = ExecutablePath,
        PackageFamilyName = PackageFamilyName,
        ApplicationUserModelId = ApplicationUserModelId,
        IsEnabled = IsEnabled,
        Target = Target?.Clone()
    };
}

public static class CustomApplicationIntegrationPolicy
{
    public static string NormalizeProcessName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string trimmed = raw.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^4];

        return trimmed.Trim();
    }

    public static bool IsRemoteBuddyProcess(string? processName, string? executablePath)
    {
        string normalized = NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(normalized) && !string.IsNullOrWhiteSpace(executablePath))
            normalized = NormalizeProcessName(Path.GetFileNameWithoutExtension(executablePath));

        return string.Equals(normalized, "RemoteBuddy.App", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(normalized, "RemoteBuddy", StringComparison.OrdinalIgnoreCase);
    }

    public static AppIntegrationDefinition? FindMatchingBuiltIn(CustomApplicationIntegration? integration)
    {
        if (integration == null)
            return null;
        return FindMatchingBuiltIn(integration.ProcessName, integration.ExecutablePath);
    }

    public static AppIntegrationDefinition? FindMatchingBuiltIn(string? processName, string? executablePath)
    {
        string normalized = NormalizeProcessName(processName);
        if (!string.IsNullOrEmpty(normalized) &&
            AppIntegrationCatalog.TryGetByProcessName(normalized, out var byProc))
        {
            return byProc;
        }

        if (!string.IsNullOrWhiteSpace(executablePath))
        {
            string exeProc = NormalizeProcessName(Path.GetFileNameWithoutExtension(executablePath));
            if (!string.IsNullOrEmpty(exeProc) &&
                AppIntegrationCatalog.TryGetByProcessName(exeProc, out var byExe))
            {
                return byExe;
            }
        }

        return null;
    }

    public static bool IsBuiltInEnabled(
        AppIntegrationDefinition builtIn,
        IReadOnlyDictionary<string, bool>? builtInEnabledMap)
    {
        if (builtInEnabledMap == null)
            return false;

        return builtInEnabledMap.TryGetValue(builtIn.Id, out bool enabled) && enabled;
    }

    public static bool IsBlockedByEnabledBuiltIn(
        CustomApplicationIntegration? integration,
        IReadOnlyDictionary<string, bool>? builtInEnabledMap,
        out AppIntegrationDefinition? blockingBuiltIn)
    {
        blockingBuiltIn = FindMatchingBuiltIn(integration);
        if (blockingBuiltIn == null)
            return false;

        if (!IsBuiltInEnabled(blockingBuiltIn, builtInEnabledMap))
        {
            blockingBuiltIn = null;
            return false;
        }

        return true;
    }

    public static bool IsBlockedByEnabledBuiltIn(
        string? processName,
        string? executablePath,
        IReadOnlyDictionary<string, bool>? builtInEnabledMap,
        out AppIntegrationDefinition? blockingBuiltIn)
    {
        blockingBuiltIn = FindMatchingBuiltIn(processName, executablePath);
        if (blockingBuiltIn == null)
            return false;

        if (!IsBuiltInEnabled(blockingBuiltIn, builtInEnabledMap))
        {
            blockingBuiltIn = null;
            return false;
        }

        return true;
    }

    public static CustomApplicationIntegration? FindActiveCustomIntegration(
        IReadOnlyList<CustomApplicationIntegration>? customIntegrations,
        string? processName,
        string? executablePath,
        string? packageFamilyName)
    {
        if (customIntegrations == null || customIntegrations.Count == 0)
            return null;

        foreach (var item in customIntegrations)
        {
            if (item != null &&
                item.IsActive &&
                !IsRemoteBuddyProcess(item.ProcessName, item.ExecutablePath) &&
                item.MatchesApplication(processName, executablePath, packageFamilyName))
            {
                return item;
            }
        }

        return null;
    }

    public static List<CustomApplicationIntegration> Sanitize(
        IEnumerable<CustomApplicationIntegration>? items,
        IReadOnlyDictionary<string, bool>? builtInEnabledMap = null)
    {
        var result = new List<CustomApplicationIntegration>();
        if (items == null)
            return result;

        foreach (var raw in items)
        {
            if (raw == null)
                continue;

            string? exePath = string.IsNullOrWhiteSpace(raw.ExecutablePath) ? null : raw.ExecutablePath.Trim();
            string procName = NormalizeProcessName(raw.ProcessName);
            if (string.IsNullOrEmpty(procName) && !string.IsNullOrEmpty(exePath))
                procName = NormalizeProcessName(Path.GetFileNameWithoutExtension(exePath));

            string? pfn = string.IsNullOrWhiteSpace(raw.PackageFamilyName) ? null : raw.PackageFamilyName.Trim();
            if (!string.IsNullOrEmpty(exePath))
            {
                string? derivedPfn = ApplicationButtonProfile.GetPackageFamilyNameFromPath(exePath);
                if (string.IsNullOrEmpty(pfn) && derivedPfn != null)
                {
                    pfn = derivedPfn;
                }
                else if (pfn != null && pfn.Contains("__", StringComparison.Ordinal) && derivedPfn != null)
                {
                    pfn = derivedPfn;
                }
            }

            if (string.IsNullOrEmpty(procName) && string.IsNullOrEmpty(pfn))
                continue;

            if (IsRemoteBuddyProcess(procName, exePath))
                continue;

            if (result.Any(existing => existing.MatchesApplication(procName, exePath, pfn)))
                continue;

            string displayName = string.IsNullOrWhiteSpace(raw.DisplayName)
                ? (!string.IsNullOrEmpty(procName) ? procName : pfn!)
                : raw.DisplayName.Trim();

            var target = raw.Target?.IsValid == true ? raw.Target.Clone() : null;

            bool blockedByBuiltIn = builtInEnabledMap != null &&
                IsBlockedByEnabledBuiltIn(procName, exePath, builtInEnabledMap, out _);

            result.Add(new CustomApplicationIntegration
            {
                Id = string.IsNullOrWhiteSpace(raw.Id) ? Guid.NewGuid().ToString("N") : raw.Id.Trim(),
                DisplayName = displayName,
                ProcessName = procName,
                ExecutablePath = exePath,
                PackageFamilyName = pfn,
                ApplicationUserModelId = string.IsNullOrWhiteSpace(raw.ApplicationUserModelId) ? null : raw.ApplicationUserModelId.Trim(),
                IsEnabled = raw.IsEnabled && target != null && !blockedByBuiltIn,
                Target = target
            });
        }

        return result;
    }
}

public sealed record CustomIntegrationUiaCandidate(
    int ControlType,
    string? LocalizedControlType,
    string? AutomationId,
    string? Name,
    string? HelpText,
    string? ClassName,
    string? AriaRole,
    string? Context,
    IReadOnlyList<int> AncestorControlTypes,
    NormalizedAccessibilityFrame? NormalizedFrame,
    bool IsEnabled,
    bool IsOffscreen,
    bool IsPassword);

public static class CustomIntegrationUiaMatcher
{
    public const int ControlTypeButton = 50000;
    public const int ControlTypeCheckBox = 50002;
    public const int ControlTypeComboBox = 50003;
    public const int ControlTypeEdit = 50004;
    public const int ControlTypeHyperlink = 50005;
    public const int ControlTypeMenuItem = 50011;
    public const int ControlTypeRadioButton = 50013;
    public const int ControlTypeCustom = 50025;
    public const int ControlTypeDocument = 50030;

    public const int SemanticMatchThreshold = 180;
    public const int FrameOnlyMatchThreshold = 160;
    public const int AmbiguityMargin = 15;

    private static readonly string[] SensitiveSubstrings =
    [
        "password",
        "passcode",
        "creditcard",
        "cardnumber",
        "securitycode",
        "secretkey",
        "apikey",
        "accesstoken",
        "密码",
        "口令",
        "验证码",
        "安全码",
        "银行卡"
    ];

    private static readonly HashSet<string> SensitiveTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "pin",
        "otp",
        "cvv",
        "cvc",
        "ssn",
        "secret",
        "token",
        "pass",
        "pwd"
    };

    public static bool IsEditableControlType(int controlType) =>
        controlType is ControlTypeEdit or ControlTypeComboBox or ControlTypeDocument or ControlTypeCustom;

    public static bool ContainsSensitiveTerms(params string?[] values)
    {
        foreach (string? raw in values)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            string normalized = AppIntegrationCatalog.Normalize(raw);
            foreach (string term in SensitiveSubstrings)
            {
                if (normalized.Contains(term, StringComparison.Ordinal))
                    return true;
            }

            foreach (string token in Tokenize(raw))
            {
                if (SensitiveTokens.Contains(token))
                    return true;
            }
        }
        return false;
    }

    public static bool PermitsCoordinateFallbackClick(
        int? controlType,
        bool isPassword,
        params string?[] labels)
    {
        if (isPassword)
            return false;

        if (controlType is ControlTypeButton or ControlTypeCheckBox or ControlTypeHyperlink or ControlTypeMenuItem or ControlTypeRadioButton)
            return false;

        if (ContainsSensitiveTerms(labels))
            return false;

        // Reject obvious non-input sensitive or excluded elements if labeled.
        return true;
    }

    /// <summary>
    /// Fast pre-filter using only cached element properties (no live ancestor COM walk).
    /// Returns false if <see cref="ScoreCandidate"/> is guaranteed to return null.
    /// </summary>
    public static bool PassesCachedPreFilter(
        CustomIntegrationUiaTarget target,
        int controlType,
        string? automationId,
        string? name,
        string? helpText,
        string? className,
        string? ariaRole,
        NormalizedAccessibilityFrame? normalizedFrame,
        bool isEnabled,
        bool isOffscreen,
        bool isPassword)
    {
        if (!isEnabled || isOffscreen || isPassword)
            return false;

        if (controlType != target.ControlType)
            return false;

        if (ContainsSensitiveTerms(automationId, name, helpText, ariaRole))
            return false;

        string targetAutoId = AppIntegrationCatalog.Normalize(target.AutomationId ?? string.Empty);
        string candidateAutoId = AppIntegrationCatalog.Normalize(automationId ?? string.Empty);
        if (!string.IsNullOrEmpty(targetAutoId) &&
            !string.IsNullOrEmpty(candidateAutoId) &&
            !string.Equals(targetAutoId, candidateAutoId, StringComparison.Ordinal))
        {
            return false;
        }

        if (target.HasOwnSemanticFingerprint)
        {
            bool hasOwnMatch =
                (!string.IsNullOrEmpty(targetAutoId) && string.Equals(targetAutoId, candidateAutoId, StringComparison.Ordinal)) ||
                NormalizedEquals(target.HelpText, helpText) ||
                NormalizedEquals(target.Name, name) ||
                ExactTrimmedEquals(target.ClassName, className) ||
                ExactTrimmedEquals(target.AriaRole, ariaRole);
            return hasOwnMatch;
        }

        if (AppIntegrationCatalog.IsExcluded(candidateAutoId) ||
            AppIntegrationCatalog.IsExcluded(AppIntegrationCatalog.Normalize(name ?? string.Empty)))
        {
            return false;
        }

        if (target.NormalizedFrame is not { IsValid: true } || normalizedFrame is not { IsValid: true })
            return false;

        return target.NormalizedFrame.ManhattanDistance(normalizedFrame) < 0.30;
    }

    public static int? ScoreCandidate(
        CustomIntegrationUiaTarget target,
        CustomIntegrationUiaCandidate candidate)
    {
        if (!candidate.IsEnabled || candidate.IsOffscreen || candidate.IsPassword)
            return null;

        if (ContainsSensitiveTerms(
                candidate.AutomationId,
                candidate.Name,
                candidate.HelpText,
                candidate.AriaRole,
                candidate.Context))
        {
            return null;
        }

        if (candidate.ControlType != target.ControlType)
            return null;

        string targetAutoId = AppIntegrationCatalog.Normalize(target.AutomationId ?? string.Empty);
        string candidateAutoId = AppIntegrationCatalog.Normalize(candidate.AutomationId ?? string.Empty);
        if (!string.IsNullOrEmpty(targetAutoId) &&
            !string.IsNullOrEmpty(candidateAutoId) &&
            !string.Equals(targetAutoId, candidateAutoId, StringComparison.Ordinal))
        {
            return null;
        }

        if (target.HasOwnSemanticFingerprint)
        {
            int score = 0;
            int ownStrongMatches = 0;

            if (!string.IsNullOrEmpty(targetAutoId) &&
                string.Equals(targetAutoId, candidateAutoId, StringComparison.Ordinal))
            {
                score += 500;
                ownStrongMatches++;
            }

            if (NormalizedEquals(target.HelpText, candidate.HelpText))
            {
                score += 220;
                ownStrongMatches++;
            }

            if (NormalizedEquals(target.Name, candidate.Name))
            {
                score += 140;
                ownStrongMatches++;
            }

            if (ExactTrimmedEquals(target.ClassName, candidate.ClassName))
            {
                score += 100;
                ownStrongMatches++;
            }

            if (ExactTrimmedEquals(target.AriaRole, candidate.AriaRole))
            {
                score += 100;
                ownStrongMatches++;
            }

            if (ownStrongMatches < 1)
                return null;

            if (ExactTrimmedEquals(target.LocalizedControlType, candidate.LocalizedControlType))
                score += 40;

            score += (int)Math.Round(ComputeTokenSimilarity(target.Context, candidate.Context) * 180.0);
            score += (int)Math.Round(ComputeAncestorSimilarity(target.AncestorControlTypes, candidate.AncestorControlTypes) * 80.0);

            if (target.NormalizedFrame is { IsValid: true } && candidate.NormalizedFrame is { IsValid: true })
            {
                double dist = target.NormalizedFrame.ManhattanDistance(candidate.NormalizedFrame);
                if (dist < 1.0)
                {
                    score += 120 - (int)(dist * 120.0);
                }
            }

            return score >= SemanticMatchThreshold ? score : null;
        }
        else
        {
            if (AppIntegrationCatalog.IsExcluded(candidateAutoId) ||
                AppIntegrationCatalog.IsExcluded(AppIntegrationCatalog.Normalize(candidate.Name ?? string.Empty)))
            {
                return null;
            }

            if (target.NormalizedFrame is not { IsValid: true } || candidate.NormalizedFrame is not { IsValid: true })
                return null;

            double dist = target.NormalizedFrame.ManhattanDistance(candidate.NormalizedFrame);
            if (dist >= 0.30)
                return null;

            int score = (int)((1.0 - dist) * 200.0);
            if (ExactTrimmedEquals(target.LocalizedControlType, candidate.LocalizedControlType))
                score += 40;

            score += (int)Math.Round(ComputeAncestorSimilarity(target.AncestorControlTypes, candidate.AncestorControlTypes) * 80.0);
            score += (int)Math.Round(ComputeTokenSimilarity(target.Context, candidate.Context) * 60.0);

            return score >= FrameOnlyMatchThreshold ? score : null;
        }
    }

    public static int SelectBestCandidateIndex(
        CustomIntegrationUiaTarget target,
        IReadOnlyList<CustomIntegrationUiaCandidate> candidates,
        out int bestScore)
    {
        bestScore = -1;
        int bestIndex = -1;
        int secondBestScore = -1;
        int qualifyingCount = 0;

        for (int i = 0; i < candidates.Count; i++)
        {
            int? score = ScoreCandidate(target, candidates[i]);
            if (!score.HasValue)
                continue;

            qualifyingCount++;
            if (score.Value > bestScore)
            {
                secondBestScore = bestScore;
                bestScore = score.Value;
                bestIndex = i;
            }
            else if (score.Value > secondBestScore)
            {
                secondBestScore = score.Value;
            }
        }

        if (bestIndex < 0)
            return -1;

        if (qualifyingCount >= 2 && bestScore < secondBestScore + AmbiguityMargin)
        {
            bestScore = -1;
            return -1;
        }

        return bestIndex;
    }

    private static bool NormalizedEquals(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return false;

        string l = AppIntegrationCatalog.Normalize(left);
        string r = AppIntegrationCatalog.Normalize(right);
        return !string.IsNullOrEmpty(l) && string.Equals(l, r, StringComparison.Ordinal);
    }

    private static bool ExactTrimmedEquals(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) &&
        !string.IsNullOrWhiteSpace(right) &&
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private static double ComputeAncestorSimilarity(IReadOnlyList<int>? target, IReadOnlyList<int>? candidate)
    {
        if (target == null || target.Count == 0 || candidate == null || candidate.Count == 0)
            return 0.0;

        int maxLen = Math.Max(target.Count, candidate.Count);
        int minLen = Math.Min(target.Count, candidate.Count);
        int matches = 0;
        for (int i = 0; i < minLen; i++)
        {
            if (target[i] == candidate[i])
                matches++;
        }

        return matches / (double)maxLen;
    }

    private static double ComputeTokenSimilarity(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
            return 0.0;

        var leftTokens = Tokenize(left);
        var rightTokens = Tokenize(right);
        if (leftTokens.Count == 0 || rightTokens.Count == 0)
            return 0.0;

        int overlap = 0;
        foreach (string token in leftTokens)
        {
            if (rightTokens.Contains(token))
                overlap++;
        }

        int union = leftTokens.Count + rightTokens.Count - overlap;
        return union > 0 ? overlap / (double)union : 0.0;
    }

    private static HashSet<string> Tokenize(string text)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int start = -1;
        for (int i = 0; i <= text.Length; i++)
        {
            bool isWordChar = i < text.Length && char.IsLetterOrDigit(text[i]);
            if (isWordChar)
            {
                if (start < 0) start = i;
            }
            else if (start >= 0)
            {
                tokens.Add(text[start..i]);
                start = -1;
            }
        }
        return tokens;
    }
}
