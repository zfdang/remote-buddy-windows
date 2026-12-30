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
    public string? TargetProcessName { get; set; }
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

    public bool MatchesProcessName(string? processName, string? executablePath = null)
    {
        string targetProc = CustomApplicationIntegrationPolicy.NormalizeProcessName(TargetProcessName);
        if (string.IsNullOrEmpty(targetProc))
            return true;

        string candidateProc = CustomApplicationIntegrationPolicy.NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(candidateProc) && !string.IsNullOrWhiteSpace(executablePath))
            candidateProc = CustomApplicationIntegrationPolicy.NormalizeProcessName(Path.GetFileNameWithoutExtension(executablePath));

        return !string.IsNullOrEmpty(candidateProc) &&
               string.Equals(targetProc, candidateProc, StringComparison.OrdinalIgnoreCase);
    }

    public CustomIntegrationInputTarget Clone()
    {
        string normalizedProcess = CustomApplicationIntegrationPolicy.NormalizeProcessName(TargetProcessName);
        return new()
        {
            Kind = Kind,
            TargetProcessName = string.IsNullOrEmpty(normalizedProcess) ? null : normalizedProcess,
            UiAutomation = UiAutomation?.Clone(),
            Coordinate = Coordinate is { IsValid: true } c ? c.Clone() : null,
            CapturedAtUtc = CapturedAtUtc
        };
    }
}

public sealed class CustomApplicationIntegration
{
    private AppFocusMode _focusMode = AppFocusMode.Custom;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string DisplayName { get; set; } = string.Empty;
    public string ProcessName { get; set; } = string.Empty;
    public string? ExecutablePath { get; set; }
    public string? PackageFamilyName { get; set; }
    public string? ApplicationUserModelId { get; set; }

    public AppFocusMode FocusMode
    {
        get => _focusMode;
        set => _focusMode = value == AppFocusMode.BuiltIn ? AppFocusMode.Off : value;
    }

    public CustomIntegrationInputTarget? Target { get; set; }
    public AppNativeVoiceConfiguration NativeVoice { get; set; } = new();

    [JsonIgnore]
    public bool HasTarget => Target?.IsValid == true;

    [JsonIgnore]
    public bool IsFocusActive => FocusMode == AppFocusMode.Custom && HasTarget;

    [JsonIgnore]
    public bool IsNativeVoiceActive => NativeVoice.IsActive;

    [JsonIgnore]
    public bool IsActive => IsFocusActive || IsNativeVoiceActive;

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
        FocusMode = FocusMode,
        Target = Target?.Clone(),
        NativeVoice = (NativeVoice ?? new AppNativeVoiceConfiguration()).Clone()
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

    public static Dictionary<string, CatalogApplicationIntegrationConfig> SanitizeCatalog(
        IDictionary<string, CatalogApplicationIntegrationConfig>? raw)
    {
        var result = new Dictionary<string, CatalogApplicationIntegrationConfig>(StringComparer.OrdinalIgnoreCase);
        if (raw == null)
            return result;

        foreach (var (key, value) in raw)
        {
            if (value == null || !AppIntegrationCatalog.TryGetById(key, out var definition))
                continue;

            var normalized = value.NormalizedForPersistence();
            if (normalized.Equals(CatalogApplicationIntegrationConfig.DefaultFor(definition)))
                continue;

            result[definition.Id] = normalized;
        }

        return result;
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
                item.IsFocusActive &&
                !IsRemoteBuddyProcess(item.ProcessName, item.ExecutablePath) &&
                item.MatchesApplication(processName, executablePath, packageFamilyName))
            {
                return item;
            }
        }

        return null;
    }

    public static List<CustomApplicationIntegration> Sanitize(
        IEnumerable<CustomApplicationIntegration>? items)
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

            // Catalog apps own their unified entry (including custom focus and native voice).
            if (FindMatchingBuiltIn(procName, exePath) != null)
                continue;

            if (result.Any(existing => existing.MatchesApplication(procName, exePath, pfn)))
                continue;

            string displayName = string.IsNullOrWhiteSpace(raw.DisplayName)
                ? (!string.IsNullOrEmpty(procName) ? procName : pfn!)
                : raw.DisplayName.Trim();

            var target = raw.Target?.IsValid == true ? raw.Target.Clone() : null;
            AppFocusMode focusMode = raw.FocusMode;
            if (!Enum.IsDefined(focusMode) || focusMode == AppFocusMode.BuiltIn)
                focusMode = AppFocusMode.Off;

            var nativeVoice = (raw.NativeVoice ?? new AppNativeVoiceConfiguration()).NormalizedForPersistence();

            result.Add(new CustomApplicationIntegration
            {
                Id = string.IsNullOrWhiteSpace(raw.Id) ? Guid.NewGuid().ToString("N") : raw.Id.Trim(),
                DisplayName = displayName,
                ProcessName = procName,
                ExecutablePath = exePath,
                PackageFamilyName = pfn,
                ApplicationUserModelId = string.IsNullOrWhiteSpace(raw.ApplicationUserModelId) ? null : raw.ApplicationUserModelId.Trim(),
                FocusMode = focusMode,
                Target = target,
                NativeVoice = nativeVoice
            });
        }

        return result;
    }
}

public static class AppIntegrationPolicy
{
    public static CatalogApplicationIntegrationConfig GetCatalogConfig(AppConfig config, AppIntegrationDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(definition);

        if (config.CatalogAppIntegrations == null ||
            !config.CatalogAppIntegrations.TryGetValue(definition.Id, out var stored) ||
            stored == null)
        {
            return CatalogApplicationIntegrationConfig.DefaultFor(definition);
        }

        var copy = stored.NormalizedForPersistence();
        if (copy.NativeVoice.Shortcut == null && definition.DefaultNativeVoice != null)
        {
            copy.NativeVoice.Shortcut = definition.DefaultNativeVoice.Shortcut;
        }
        return copy;
    }

    public static List<AppIntegrationEntry> GetUnifiedEntries(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var entries = new List<AppIntegrationEntry>(AppIntegrationCatalog.All.Count + (config.CustomAppIntegrations?.Count ?? 0));

        foreach (var definition in AppIntegrationCatalog.All)
        {
            entries.Add(MakeCatalogEntry(config, definition));
        }

        if (config.CustomAppIntegrations != null)
        {
            foreach (var custom in config.CustomAppIntegrations)
            {
                if (custom != null)
                    entries.Add(MakeUserEntry(custom));
            }
        }

        return entries;
    }

    public static List<AppIntegrationEntry> GetSortedEntries(AppConfig config) =>
        AppIntegrationEntry.Sort(GetUnifiedEntries(config));

    public static AppIntegrationEntry? FindEntryById(AppConfig config, string? entryId)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrWhiteSpace(entryId))
            return null;

        if (entryId.StartsWith(AppIntegrationEntry.CatalogIdPrefix, StringComparison.Ordinal))
        {
            string catalogId = entryId[AppIntegrationEntry.CatalogIdPrefix.Length..];
            return AppIntegrationCatalog.TryGetById(catalogId, out var definition)
                ? MakeCatalogEntry(config, definition)
                : null;
        }

        if (entryId.StartsWith(AppIntegrationEntry.UserIdPrefix, StringComparison.Ordinal))
        {
            string userId = entryId[AppIntegrationEntry.UserIdPrefix.Length..];
            var custom = config.CustomAppIntegrations?.FirstOrDefault(item =>
                item != null && string.Equals(item.Id, userId, StringComparison.Ordinal));
            return custom != null ? MakeUserEntry(custom) : null;
        }

        return null;
    }

    public static AppIntegrationEntry? FindEntryMatching(
        AppConfig config,
        string? processName,
        string? executablePath,
        string? packageFamilyName)
    {
        ArgumentNullException.ThrowIfNull(config);

        var builtIn = CustomApplicationIntegrationPolicy.FindMatchingBuiltIn(processName, executablePath);
        if (builtIn != null)
            return MakeCatalogEntry(config, builtIn);

        var custom = config.CustomAppIntegrations?.FirstOrDefault(item =>
            item != null &&
            !CustomApplicationIntegrationPolicy.IsRemoteBuddyProcess(item.ProcessName, item.ExecutablePath) &&
            item.MatchesApplication(processName, executablePath, packageFamilyName));
        return custom != null ? MakeUserEntry(custom) : null;
    }

    public static ResolvedFocusTarget? ResolveActiveFocusTarget(
        AppConfig config,
        string? processName,
        string? executablePath,
        string? packageFamilyName)
    {
        var entry = FindEntryMatching(config, processName, executablePath, packageFamilyName);
        if (entry == null)
            return null;

        return entry.FocusMode switch
        {
            AppFocusMode.BuiltIn when entry.CatalogDefinition != null =>
                new ResolvedFocusTarget(entry.CatalogDefinition.Id, entry.DisplayName, IsCustom: false),
            AppFocusMode.Custom when entry.CustomFocusTarget?.IsValid == true =>
                entry.CustomFocusTarget.MatchesProcessName(processName, executablePath)
                    ? new ResolvedFocusTarget(entry.Id, entry.DisplayName, IsCustom: true, CustomTarget: entry.CustomFocusTarget.Clone())
                    : entry.CatalogDefinition != null
                        ? new ResolvedFocusTarget(entry.CatalogDefinition.Id, entry.DisplayName, IsCustom: false)
                        : null,
            _ => null
        };
    }

    public static (string EntryId, string DisplayName, AppNativeVoiceConfiguration Config)? ResolveActiveNativeVoice(
        AppConfig config,
        string? processName,
        string? executablePath,
        string? packageFamilyName)
    {
        var entry = FindEntryMatching(config, processName, executablePath, packageFamilyName);
        if (entry == null || !entry.NativeVoice.IsActive)
            return null;

        string name = entry.CatalogDefinition?.LiteralDisplayName ?? entry.DisplayName;
        return (entry.Id, name, entry.NativeVoice.Clone());
    }

    public static bool HasAnyEnabledNonF5NativeVoiceIntegration(AppConfig? config)
    {
        if (config == null)
            return false;

        foreach (var entry in GetUnifiedEntries(config))
        {
            if (!entry.IsNativeVoiceActive)
                continue;

            bool isBareF5 = ShortcutKeyParser.TryParse(entry.NativeVoice.Shortcut, out var mods, out ushort key) &&
                            key == 0x74 && mods.Count == 0;
            if (!isBareF5)
                return true;
        }

        return false;
    }

    public static void UpdateCatalogConfig(
        AppConfig config,
        string catalogId,
        Action<CatalogApplicationIntegrationConfig> mutate)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(mutate);

        if (!AppIntegrationCatalog.TryGetById(catalogId, out var definition))
            return;

        config.CatalogAppIntegrations ??= new Dictionary<string, CatalogApplicationIntegrationConfig>(StringComparer.OrdinalIgnoreCase);
        var defaultConfig = CatalogApplicationIntegrationConfig.DefaultFor(definition);
        var current = config.CatalogAppIntegrations.TryGetValue(definition.Id, out var stored) && stored != null
            ? stored.Clone()
            : defaultConfig.Clone();

        mutate(current);
        var normalized = current.NormalizedForPersistence();
        if (normalized.Equals(defaultConfig))
        {
            config.CatalogAppIntegrations.Remove(definition.Id);
        }
        else
        {
            config.CatalogAppIntegrations[definition.Id] = normalized;
        }
    }

    public static void SetFocusMode(AppConfig config, string entryId, AppFocusMode mode)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrWhiteSpace(entryId))
            return;

        if (entryId.StartsWith(AppIntegrationEntry.CatalogIdPrefix, StringComparison.Ordinal))
        {
            string catalogId = entryId[AppIntegrationEntry.CatalogIdPrefix.Length..];
            UpdateCatalogConfig(config, catalogId, cfg => cfg.FocusMode = mode);
            return;
        }

        if (entryId.StartsWith(AppIntegrationEntry.UserIdPrefix, StringComparison.Ordinal))
        {
            string userId = entryId[AppIntegrationEntry.UserIdPrefix.Length..];
            var custom = config.CustomAppIntegrations?.FirstOrDefault(item =>
                item != null && string.Equals(item.Id, userId, StringComparison.Ordinal));
            if (custom != null)
            {
                custom.FocusMode = mode == AppFocusMode.BuiltIn ? AppFocusMode.Off : mode;
            }
        }
    }

    public static bool SaveRecordedCustomFocusTarget(AppConfig config, string entryId, CustomIntegrationInputTarget target)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (target == null || !target.IsValid || string.IsNullOrWhiteSpace(entryId))
            return false;

        if (entryId.StartsWith(AppIntegrationEntry.CatalogIdPrefix, StringComparison.Ordinal))
        {
            string catalogId = entryId[AppIntegrationEntry.CatalogIdPrefix.Length..];
            if (!AppIntegrationCatalog.TryGetById(catalogId, out _))
                return false;

            UpdateCatalogConfig(config, catalogId, cfg =>
            {
                cfg.CustomFocusTarget = target.Clone();
                cfg.FocusMode = AppFocusMode.Custom;
            });
            return true;
        }

        if (entryId.StartsWith(AppIntegrationEntry.UserIdPrefix, StringComparison.Ordinal))
        {
            string userId = entryId[AppIntegrationEntry.UserIdPrefix.Length..];
            var custom = config.CustomAppIntegrations?.FirstOrDefault(item =>
                item != null && string.Equals(item.Id, userId, StringComparison.Ordinal));
            if (custom == null)
                return false;

            custom.Target = target.Clone();
            custom.FocusMode = AppFocusMode.Custom;
            return true;
        }

        return false;
    }

    public static void SetNativeVoice(AppConfig config, string entryId, AppNativeVoiceConfiguration voiceConfig)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(voiceConfig);
        if (string.IsNullOrWhiteSpace(entryId))
            return;

        var normalized = voiceConfig.NormalizedForPersistence();
        if (entryId.StartsWith(AppIntegrationEntry.CatalogIdPrefix, StringComparison.Ordinal))
        {
            string catalogId = entryId[AppIntegrationEntry.CatalogIdPrefix.Length..];
            UpdateCatalogConfig(config, catalogId, cfg => cfg.NativeVoice = normalized);
            return;
        }

        if (entryId.StartsWith(AppIntegrationEntry.UserIdPrefix, StringComparison.Ordinal))
        {
            string userId = entryId[AppIntegrationEntry.UserIdPrefix.Length..];
            var custom = config.CustomAppIntegrations?.FirstOrDefault(item =>
                item != null && string.Equals(item.Id, userId, StringComparison.Ordinal));
            if (custom != null)
            {
                custom.NativeVoice = normalized;
            }
        }
    }

    public static void SetAllIntegrations(AppConfig config, bool enableFocusOnly)
    {
        ArgumentNullException.ThrowIfNull(config);

        foreach (var definition in AppIntegrationCatalog.All)
        {
            var current = GetCatalogConfig(config, definition);
            if (enableFocusOnly)
            {
                if (current.FocusMode == AppFocusMode.Off)
                {
                    UpdateCatalogConfig(config, definition.Id, cfg => cfg.FocusMode = AppFocusMode.BuiltIn);
                }
            }
            else
            {
                UpdateCatalogConfig(config, definition.Id, cfg =>
                {
                    cfg.FocusMode = AppFocusMode.Off;
                    cfg.NativeVoice = cfg.NativeVoice?.Clone() ?? AppNativeVoiceConfiguration.DefaultFor(definition.DefaultNativeVoice);
                    cfg.NativeVoice.IsEnabled = false;
                });
            }
        }

        if (config.CustomAppIntegrations != null)
        {
            foreach (var custom in config.CustomAppIntegrations)
            {
                if (custom == null)
                    continue;

                if (enableFocusOnly)
                {
                    if (custom.FocusMode == AppFocusMode.Off && custom.HasTarget)
                    {
                        custom.FocusMode = AppFocusMode.Custom;
                    }
                }
                else
                {
                    custom.FocusMode = AppFocusMode.Off;
                    custom.NativeVoice ??= new AppNativeVoiceConfiguration();
                    custom.NativeVoice.IsEnabled = false;
                }
            }
        }
    }

    public static bool HasAnyEnabledNativeVoiceIntegration(AppConfig config) =>
        GetUnifiedEntries(config).Any(entry => entry.IsNativeVoiceActive);

    public static string[] BuildDiagnosticIntegrationSummaries(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var summaries = new List<string>();

        foreach (var entry in GetUnifiedEntries(config))
        {
            if (!entry.IsActive)
                continue;

            var parts = new List<string>(2);
            if (entry.IsFocusActive)
            {
                if (entry.FocusMode == AppFocusMode.BuiltIn)
                {
                    parts.Add("focus=builtIn");
                }
                else
                {
                    string kind = entry.CustomFocusTarget?.Kind == CustomIntegrationTargetKind.WindowCoordinate
                        ? "coord"
                        : "uia";
                    parts.Add($"focus=custom:{kind}");
                }
            }

            if (entry.IsNativeVoiceActive && !string.IsNullOrWhiteSpace(entry.NativeVoice.Shortcut))
            {
                string gesture = entry.NativeVoice.GestureMode == AppNativeVoiceGestureMode.Hold ? "hold" : "toggle";
                parts.Add($"voice={gesture}:{entry.NativeVoice.Shortcut}");
            }

            string baseId;
            if (entry.CatalogDefinition != null)
            {
                baseId = entry.CatalogDefinition.Id;
            }
            else if (entry.UserIntegration != null)
            {
                string ident = !string.IsNullOrEmpty(entry.UserIntegration.ProcessName)
                    ? entry.UserIntegration.ProcessName
                    : entry.UserIntegration.PackageFamilyName ?? entry.DisplayName;
                baseId = $"custom:{ident}";
            }
            else
            {
                baseId = entry.Id;
            }

            summaries.Add(parts.Count == 1 && parts[0] == "focus=builtIn"
                ? baseId
                : $"{baseId}({string.Join(",", parts)})");
        }

        return summaries.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static AppIntegrationEntry MakeCatalogEntry(AppConfig config, AppIntegrationDefinition definition)
    {
        var cfg = GetCatalogConfig(config, definition);
        return new AppIntegrationEntry(
            Id: AppIntegrationEntry.CatalogId(definition.Id),
            CatalogDefinition: definition,
            UserIntegration: null,
            DisplayName: definition.GetDisplayName(),
            BuiltInFocusDetailKey: definition.DetailKey,
            DefaultNativeVoicePreset: definition.DefaultNativeVoice,
            FocusMode: cfg.FocusMode,
            CustomFocusTarget: cfg.CustomFocusTarget?.Clone(),
            NativeVoice: cfg.NativeVoice.Clone());
    }

    private static AppIntegrationEntry MakeUserEntry(CustomApplicationIntegration custom)
    {
        var focusMode = custom.FocusMode == AppFocusMode.BuiltIn ? AppFocusMode.Off : custom.FocusMode;
        return new AppIntegrationEntry(
            Id: AppIntegrationEntry.UserId(custom.Id),
            CatalogDefinition: null,
            UserIntegration: custom.Clone(),
            DisplayName: custom.DisplayName,
            BuiltInFocusDetailKey: null,
            DefaultNativeVoicePreset: null,
            FocusMode: focusMode,
            CustomFocusTarget: custom.Target?.IsValid == true ? custom.Target.Clone() : null,
            NativeVoice: (custom.NativeVoice ?? new AppNativeVoiceConfiguration()).Clone());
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

    private static bool HasRecordedPrompt(CustomIntegrationUiaTarget target) =>
        AppIntegrationCatalog.Normalize(target.Name ?? string.Empty).Length > 0 ||
        AppIntegrationCatalog.Normalize(target.HelpText ?? string.Empty).Length > 0;

    // Cached bounds can rule out a changed prompt before the live ancestor walk.
    private static bool CanMatchChangedPrompt(
        CustomIntegrationUiaTarget target, NormalizedAccessibilityFrame? current,
        string? automationId, string? name, string? helpText, string? className, string? ariaRole)
    {
        if (!HasRecordedPrompt(target) || !string.IsNullOrWhiteSpace(target.AutomationId) ||
            target.ControlType is not (ControlTypeEdit or ControlTypeDocument) ||
            target.AncestorControlTypes.Count < 2 ||
            (!string.IsNullOrWhiteSpace(target.AriaRole) && !string.IsNullOrWhiteSpace(ariaRole) &&
                !ExactTrimmedEquals(target.AriaRole, ariaRole)) ||
            target.NormalizedFrame is not { IsValid: true } recorded || current is not { IsValid: true } ||
            AppIntegrationCatalog.IsExcluded(AppIntegrationCatalog.Normalize($"{automationId} {name} {helpText} {ariaRole}")))
            return false;

        double horizontal = Math.Abs(recorded.X - current.X) + Math.Abs(recorded.Width - current.Width);
        double centerX = Math.Abs((recorded.X + recorded.Width / 2) - (current.X + current.Width / 2));
        if (centerX >= Math.Min(recorded.Width, current.Width) / 2)
            return false;

        double smallHeight = Math.Min(recorded.Height, current.Height);
        double centerY = Math.Abs((recorded.Y + recorded.Height / 2) - (current.Y + current.Height / 2));
        if (recorded.ManhattanDistance(current) < 0.12 && centerY < smallHeight / 2)
            return true;

        // An exact class match can support a sidebar resize, but never identify a field alone.
        // Require the same bottom edge and a bounded change in height for growing drafts.
        double bottomDrift = Math.Abs((recorded.Y + recorded.Height) - (current.Y + current.Height));
        double horizontalLimit = ExactTrimmedEquals(target.ClassName, className) ? 0.30 : 0.06;
        return horizontal < horizontalLimit && bottomDrift < Math.Min(0.015, smallHeight / 4) &&
            Math.Max(recorded.Height, current.Height) <= 4 * smallHeight &&
            Math.Abs(recorded.Height - current.Height) <= 0.18;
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
                (!HasRecordedPrompt(target) && (ExactTrimmedEquals(target.ClassName, className) ||
                    ExactTrimmedEquals(target.AriaRole, ariaRole)));
            return hasOwnMatch || CanMatchChangedPrompt(target, normalizedFrame, automationId, name, helpText, className, ariaRole);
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

            // A shared textbox class or ARIA role alone cannot identify a changed prompt.
            if (ownStrongMatches == 0 && HasRecordedPrompt(target))
            {
                if (!CanMatchChangedPrompt(target, candidate.NormalizedFrame, candidate.AutomationId,
                        candidate.Name, candidate.HelpText, candidate.ClassName, candidate.AriaRole) ||
                    ComputeAncestorSimilarity(target.AncestorControlTypes, candidate.AncestorControlTypes) < 0.75)
                    return null;

                // Semantic matches always win. Multiple structural matches tie and are rejected.
                return SemanticMatchThreshold - AmbiguityMargin;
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
        out int bestScore,
        out bool ambiguous)
    {
        ambiguous = false;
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
            ambiguous = true;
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
