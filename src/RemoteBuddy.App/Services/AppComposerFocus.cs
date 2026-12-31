// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Integrations;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.Services;

internal readonly record struct CapturedForegroundApp(
    nint Window,
    uint ProcessId,
    string ProcessName,
    string? ExecutablePath,
    string? PackageFamilyName);

internal readonly record struct AppFocusTarget(
    nint Window,
    uint ProcessId,
    string IntegrationId,
    string? DisplayName = null,
    CustomIntegrationInputTarget? CustomTarget = null);

internal enum AppFocusResult
{
    ExistingInput,
    ComposerFocused,
    ComposerUnavailable,
    ForegroundChanged,
    TimedOut
}

internal interface IAppComposerFocus
{
    CapturedForegroundApp? CaptureForeground() => null;
    AppFocusTarget? Capture(RemoteBuddy.Core.Models.AppConfig config);
    AppFocusTarget? ResolveFocusTarget(CapturedForegroundApp foreground, RemoteBuddy.Core.Models.AppConfig config)
    {
        var resolved = AppIntegrationPolicy.ResolveActiveFocusTarget(
            config,
            foreground.ProcessName,
            foreground.ExecutablePath,
            foreground.PackageFamilyName);
        return resolved == null
            ? null
            : new AppFocusTarget(
                foreground.Window,
                foreground.ProcessId,
                resolved.IntegrationId,
                resolved.DisplayName,
                resolved.CustomTarget);
    }
    AppFocusTarget? CaptureForegroundForExplicitFocus(RemoteBuddy.Core.Models.AppConfig config) => null;
    bool IsForeground(AppFocusTarget target);
    bool IsForeground(nint window, uint processId) => IsForeground(new AppFocusTarget(window, processId, string.Empty));
    Task<AppFocusResult> FocusAsync(AppFocusTarget target, Func<bool> isVoiceLive, CancellationToken cancellationToken);
    Task<AppFocusResult> TestFocusCustomIntegrationAsync(AppIntegrationEntry entry, CancellationToken cancellationToken) =>
        Task.FromResult(AppFocusResult.ComposerUnavailable);
}

internal sealed class NoOpAppComposerFocus : IAppComposerFocus
{
    public static NoOpAppComposerFocus Instance { get; } = new();
    public AppFocusTarget? Capture(RemoteBuddy.Core.Models.AppConfig config) => null;
    public bool IsForeground(AppFocusTarget target) => false;
    public Task<AppFocusResult> FocusAsync(AppFocusTarget target, Func<bool> isVoiceLive, CancellationToken cancellationToken) =>
        Task.FromResult(AppFocusResult.ComposerUnavailable);
}

internal sealed partial class AppComposerFocus : IAppComposerFocus
{
    internal static readonly TimeSpan FocusTimeout = TimeSpan.FromMilliseconds(350);
    private const uint UiaConnectionTimeoutMs = 200;
    // Aligned with FocusTimeout so a stalled UIA3 call never outlives WaitAsync(FocusTimeout)
    // or holds _findingComposer past the focus budget.
    private const uint UiaTransactionTimeoutMs = 350;
    private const int MaximumElements = 180;
    private const int MaxCachedWindows = 16;
    private const int MaxColdStartRetries = 2;
    private const int ColdStartRetryDelayMs = 60;
    private const int ColdStartMinimumRemainingMs = 80;
    private const int AdjacentButtonHorizontalMarginPx = 160;
    private const int AdjacentButtonVerticalBelowMarginPx = 160;
    private const int AdjacentButtonVerticalAboveMarginPx = 60;
    private const int MaxComposerButtonsToInspect = 200;
    private const int LeadingButtonsToInspectWhenTruncated = 40;
    private int _findingComposer;
    private readonly object _cacheLock = new();
    private readonly Dictionary<(nint Window, uint ProcessId), (IUIAutomationElement Element, string IntegrationId)> _composerCache = new();
    private readonly Dictionary<(nint Window, uint ProcessId), string> _coordinateFallbackCache = new();
    private readonly Lazy<IUIAutomation> _uia = new(
        () => NativeUiAutomation.Create(connectionTimeoutMs: UiaConnectionTimeoutMs, transactionTimeoutMs: UiaTransactionTimeoutMs),
        LazyThreadSafetyMode.ExecutionAndPublication);

    public CapturedForegroundApp? CaptureForeground()
    {
        nint window = GetForegroundWindow();
        if (window == 0 || GetWindowThreadProcessId(window, out uint processId) == 0 ||
            processId == Environment.ProcessId)
        {
            return null;
        }
        try
        {
            using var process = Process.GetProcessById((int)processId);
            string processName = process.ProcessName;
            string? executablePath = ForegroundApplication.ReadExecutablePath(processId);
            string? packageFamilyName = ForegroundApplication.TryReadPackageFamilyName(processId);
            return new CapturedForegroundApp(window, processId, processName, executablePath, packageFamilyName);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    public AppFocusTarget? Capture(RemoteBuddy.Core.Models.AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var foreground = CaptureForeground();
        return foreground is { } fg ? ((IAppComposerFocus)this).ResolveFocusTarget(fg, config) : null;
    }

    public AppFocusTarget? CaptureForegroundForExplicitFocus(RemoteBuddy.Core.Models.AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var foreground = CaptureForeground();
        return foreground is { } fg ? ResolveExplicitFocusTarget(fg, config) : null;
    }

    internal static AppFocusTarget ResolveExplicitFocusTarget(
        CapturedForegroundApp fg,
        RemoteBuddy.Core.Models.AppConfig config)
    {
        var entry = AppIntegrationPolicy.FindEntryMatching(config, fg.ProcessName, fg.ExecutablePath, fg.PackageFamilyName);
        if (entry != null &&
            entry.CustomFocusTarget?.IsValid == true &&
            entry.CustomFocusTarget.MatchesProcessName(fg.ProcessName, fg.ExecutablePath) &&
            (entry.FocusMode == AppFocusMode.Custom || !entry.HasBuiltInFocus))
        {
            return new AppFocusTarget(fg.Window, fg.ProcessId, entry.Id, entry.DisplayName, entry.CustomFocusTarget.Clone());
        }

        string? id = GetIntegrationId(fg.ProcessName);
        return new AppFocusTarget(fg.Window, fg.ProcessId, id ?? "generic", entry?.DisplayName);
    }

    internal static string? GetIntegrationId(string processName) =>
        AppIntegrationCatalog.TryGetByProcessName(processName, out var definition) ? definition.Id : null;

    public bool IsForeground(AppFocusTarget target) => IsForeground(target.Window, target.ProcessId);

    public bool IsForeground(nint window, uint processId) =>
        GetForegroundWindow() == window &&
        GetWindowThreadProcessId(window, out uint currentPid) != 0 &&
        currentPid == processId;

    public Task<AppFocusResult> FocusAsync(AppFocusTarget target, Func<bool> isVoiceLive, CancellationToken cancellationToken) =>
        FocusAsync(target, isVoiceLive, cancellationToken, skipExistingInputCheck: false);

    internal Task<AppFocusResult> FocusAsync(
        AppFocusTarget target,
        Func<bool> isVoiceLive,
        CancellationToken cancellationToken,
        bool skipExistingInputCheck)
    {
        if (Interlocked.CompareExchange(ref _findingComposer, 1, 0) != 0)
            return Task.FromResult(AppFocusResult.ComposerUnavailable);

        // UI Automation providers can block. Keep their work off the UI thread and
        // allow only one outstanding traversal, including after a timeout.
        return Task.Run(() =>
        {
            try
            {
                return Focus(target, isVoiceLive, cancellationToken, skipExistingInputCheck);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or
                UnauthorizedAccessException or ArgumentException)
            {
                AppLogger.Info($"Application integration provider error: app={target.IntegrationId}, type={ex.GetType().Name}, code=0x{ex.HResult:X8}", "AppComposerFocus");
                return AppFocusResult.ComposerUnavailable;
            }
            finally
            {
                Volatile.Write(ref _findingComposer, 0);
            }
        });
    }

    internal readonly record struct WorkBuddyEditCandidate(
        int Index,
        bool HasExplicitScore,
        bool HasComposerButton,
        int Width,
        double Bottom);

    internal readonly record struct ChatGptEditCandidate(
        int Index,
        bool HasComposerButtons,
        int Width,
        int Bottom);

    private AppFocusResult Focus(
        AppFocusTarget target,
        Func<bool> isVoiceLive,
        CancellationToken cancellationToken,
        bool skipExistingInputCheck = false)
    {
        var elapsed = Stopwatch.StartNew();
        AppFocusResult? CheckTarget()
        {
            if (cancellationToken.IsCancellationRequested || elapsed.Elapsed >= FocusTimeout || !isVoiceLive())
                return AppFocusResult.TimedOut;
            return IsForeground(target) ? null : AppFocusResult.ForegroundChanged;
        }

        if (CheckTarget() is { } beforeScan) return beforeScan;

        var uia = _uia.Value;
        var candidateCacheRequest = CreateCandidateCacheRequest(uia);
        if (!skipExistingInputCheck && HasEditableFocus(uia, candidateCacheRequest, out var existingFocus))
        {
            CacheExistingFocusIfComposer(target, existingFocus);
            return AppFocusResult.ExistingInput;
        }

        if (target.CustomTarget is { } customTarget)
        {
            return FocusCustomIntegration(
                uia,
                candidateCacheRequest,
                target,
                target.DisplayName ?? target.IntegrationId,
                customTarget,
                CheckTarget,
                elapsed,
                skipExistingInputCheck);
        }

        if (TryFocusCachedComposer(uia, candidateCacheRequest, target, CheckTarget, elapsed) is { } cachedResult)
            return cachedResult;

        var profile = AppIntegrationCatalog.TryGetById(target.IntegrationId, out var integration)
            ? integration.Focus
            : ComposerFocusProfile.Generic;
        if (profile.CoordinateFallback is { } cachedFallback && TryHasCachedCoordinateFallback(target))
        {
            var cachedCoordResult = FocusBuiltInCoordinateFallback(
                uia,
                candidateCacheRequest,
                target,
                cachedFallback,
                CheckTarget,
                elapsed,
                skipExistingInputCheck);
            if (cachedCoordResult == AppFocusResult.ComposerUnavailable)
            {
                EvictCachedCoordinateFallback(target);
            }
            return cachedCoordResult;
        }

        var controlWalker = uia.ControlViewWalker;
        var buttonNameCacheRequest = CreateButtonNameCacheRequest(uia);
        var root = uia.ElementFromHandle(target.Window);
        var fullCondition = BuildEnabledOnscreenInputCondition(uia, profile.ScanControlKinds);
        var candidates = root.FindAllBuildCache(UiaIds.TreeScopeDescendants, fullCondition, candidateCacheRequest);
        int scanRetries = 0;
        while (profile.CoordinateFallback == null &&
               candidates.Length == 0 &&
               scanRetries < MaxColdStartRetries &&
               elapsed.ElapsedMilliseconds + ColdStartRetryDelayMs + ColdStartMinimumRemainingMs <= FocusTimeout.TotalMilliseconds)
        {
            if (CheckTarget() is { } beforeRetry) return beforeRetry;
            Thread.Sleep(ColdStartRetryDelayMs);
            if (CheckTarget() is { } afterRetryWait) return afterRetryWait;
            candidates = root.FindAllBuildCache(UiaIds.TreeScopeDescendants, fullCondition, candidateCacheRequest);
            scanRetries++;
        }
        if (candidates.Length == 0)
        {
            int winW = 0;
            int winH = 0;
            if (GetWindowRect(target.Window, out var diagRect))
            {
                winW = diagRect.Right - diagRect.Left;
                winH = diagRect.Bottom - diagRect.Top;
            }
            var focusedInfo = ReadFocusedElementInfo(uia);
            AppLogger.Info(
                $"Application integration input controls: app={target.IntegrationId}, candidates=0, retries={scanRetries}, winW={winW}, winH={winH}, focusedType={focusedInfo.ControlType?.ToString() ?? "none"}, elapsedMs={elapsed.ElapsedMilliseconds}",
                "AppComposerFocus");
        }
        else
        {
            AppLogger.Info($"Application integration input controls: app={target.IntegrationId}, candidates={candidates.Length}, retries={scanRetries}, elapsedMs={elapsed.ElapsedMilliseconds}", "AppComposerFocus");
        }

        double maxContainerHeight = GetMaxComposerContainerHeight(target.Window);
        var composer = SelectComposerFromCollection(
            uia,
            controlWalker,
            buttonNameCacheRequest,
            target,
            profile,
            candidates,
            MaximumElements,
            maxContainerHeight,
            () => IsForeground(target),
            logCandidates: true,
            out int matchingControls,
            out bool ambiguous);

        if (composer != null)
        {
            StoreCachedComposer(target, composer);
        }

        if (CheckTarget() is { } afterScan)
        {
            AppLogger.Info(
                $"Application integration cached after timeout: app={target.IntegrationId}, cached={composer != null}, elapsedMs={elapsed.ElapsedMilliseconds}",
                "AppComposerFocus");
            return afterScan;
        }

        if (composer == null && !ambiguous && profile.CoordinateFallback is { } coordinateFallback)
        {
            var coordResult = FocusBuiltInCoordinateFallback(
                uia,
                candidateCacheRequest,
                target,
                coordinateFallback,
                CheckTarget,
                elapsed,
                skipExistingInputCheck);
            if (coordResult == AppFocusResult.ComposerFocused)
            {
                StoreCachedCoordinateFallback(target);
            }
            return coordResult;
        }

        if (composer == null)
        {
            AppLogger.Info($"Application integration search: app={target.IntegrationId}, candidates={candidates.Length}, matching={matchingControls}, ambiguous={ambiguous}", "AppComposerFocus");
            return AppFocusResult.ComposerUnavailable;
        }

        return FocusResolvedComposer(uia, candidateCacheRequest, target, composer, CheckTarget, elapsed);
    }

    private static IUIAutomationCacheRequest CreateCandidateCacheRequest(IUIAutomation uia)
    {
        var cache = uia.CreateCacheRequest();
        cache.TreeScope = UiaIds.TreeScopeElement;
        cache.AutomationElementMode = UiaIds.AutomationElementModeFull;
        cache.AddProperty(UiaIds.PropertyProcessId);
        cache.AddProperty(UiaIds.PropertyControlType);
        cache.AddProperty(UiaIds.PropertyIsEnabled);
        cache.AddProperty(UiaIds.PropertyIsOffscreen);
        cache.AddProperty(UiaIds.PropertyIsPassword);
        cache.AddProperty(UiaIds.PropertyIsKeyboardFocusable);
        cache.AddProperty(UiaIds.PropertyHasKeyboardFocus);
        cache.AddProperty(UiaIds.PropertyAutomationId);
        cache.AddProperty(UiaIds.PropertyName);
        cache.AddProperty(UiaIds.PropertyHelpText);
        cache.AddProperty(UiaIds.PropertyAriaRole);
        cache.AddProperty(UiaIds.PropertyBoundingRectangle);
        cache.AddProperty(UiaIds.PropertyIsValuePatternAvailable);
        cache.AddProperty(UiaIds.PropertyValueIsReadOnly);
        cache.AddPattern(UiaIds.PatternValue);
        return cache;
    }

    private static IUIAutomationCacheRequest CreateButtonNameCacheRequest(IUIAutomation uia)
    {
        var cache = uia.CreateCacheRequest();
        cache.TreeScope = UiaIds.TreeScopeElement;
        cache.AutomationElementMode = UiaIds.AutomationElementModeNone;
        cache.AddProperty(UiaIds.PropertyName);
        cache.AddProperty(UiaIds.PropertyBoundingRectangle);
        return cache;
    }

    private static IUIAutomationCondition BuildEnabledOnscreenInputCondition(
        IUIAutomation uia,
        IReadOnlyList<ComposerControlKind> scanControlKinds)
    {
        var inputCondition = BuildInputCondition(uia, scanControlKinds);
        var enabledCondition = uia.CreatePropertyCondition(UiaIds.PropertyIsEnabled, true);
        var onscreenCondition = uia.CreatePropertyCondition(UiaIds.PropertyIsOffscreen, false);
        return uia.CreateAndConditionFromArray([inputCondition, enabledCondition, onscreenCondition]);
    }

    private static IUIAutomationCondition BuildInputCondition(
        IUIAutomation uia,
        IReadOnlyList<ComposerControlKind> scanControlKinds)
    {
        var conditions = new List<IUIAutomationCondition>(scanControlKinds.Count);
        var valuePatternKinds = new List<IUIAutomationCondition>(2);

        foreach (var kind in scanControlKinds)
        {
            switch (kind)
            {
                case ComposerControlKind.Edit:
                    conditions.Add(uia.CreatePropertyCondition(UiaIds.PropertyControlType, UiaIds.ControlTypeEdit));
                    break;
                case ComposerControlKind.ComboBox:
                    conditions.Add(uia.CreatePropertyCondition(UiaIds.PropertyControlType, UiaIds.ControlTypeComboBox));
                    break;
                case ComposerControlKind.Custom:
                    valuePatternKinds.Add(uia.CreatePropertyCondition(UiaIds.PropertyControlType, UiaIds.ControlTypeCustom));
                    break;
                case ComposerControlKind.Document:
                    valuePatternKinds.Add(uia.CreatePropertyCondition(UiaIds.PropertyControlType, UiaIds.ControlTypeDocument));
                    break;
            }
        }

        if (valuePatternKinds.Count > 0)
        {
            var kindCondition = valuePatternKinds.Count == 1
                ? valuePatternKinds[0]
                : uia.CreateOrConditionFromArray([.. valuePatternKinds]);
            var valueAvailable = uia.CreatePropertyCondition(UiaIds.PropertyIsValuePatternAvailable, true);
            var focusable = uia.CreatePropertyCondition(UiaIds.PropertyIsKeyboardFocusable, true);
            var textboxRole = uia.CreatePropertyConditionEx(
                UiaIds.PropertyAriaRole,
                "textbox",
                UiaIds.PropertyConditionFlagsIgnoreCase);
            var searchboxRole = uia.CreatePropertyConditionEx(
                UiaIds.PropertyAriaRole,
                "searchbox",
                UiaIds.PropertyConditionFlagsIgnoreCase);
            var comboboxRole = uia.CreatePropertyConditionEx(
                UiaIds.PropertyAriaRole,
                "combobox",
                UiaIds.PropertyConditionFlagsIgnoreCase);
            var editableRoles = uia.CreateOrConditionFromArray([textboxRole, searchboxRole, comboboxRole]);
            var ariaEditable = uia.CreateAndCondition(focusable, editableRoles);
            var writableOrAriaEditable = uia.CreateOrCondition(valueAvailable, ariaEditable);
            conditions.Add(uia.CreateAndCondition(kindCondition, writableOrAriaEditable));
        }

        if (conditions.Count == 0)
            return uia.CreatePropertyCondition(UiaIds.PropertyControlType, UiaIds.ControlTypeEdit);

        return conditions.Count == 1
            ? conditions[0]
            : uia.CreateOrConditionFromArray([.. conditions]);
    }

    private AppFocusResult FocusResolvedComposer(
        IUIAutomation uia,
        IUIAutomationCacheRequest candidateCacheRequest,
        AppFocusTarget target,
        IUIAutomationElement composer,
        Func<AppFocusResult?> checkTarget,
        Stopwatch elapsed)
    {
        StoreCachedComposer(target, composer);
        var result = TryFocusElement(uia, candidateCacheRequest, target, composer, checkTarget, out string focusMethod);
        if (result == AppFocusResult.ComposerFocused)
        {
            AppLogger.Info($"Application integration focused: app={target.IntegrationId}, method={focusMethod}, elapsedMs={elapsed.ElapsedMilliseconds}", "AppComposerFocus");
        }
        else if (result == AppFocusResult.ComposerUnavailable)
        {
            AppLogger.Info($"Application integration focus unconfirmed: app={target.IntegrationId}, elapsedMs={elapsed.ElapsedMilliseconds}", "AppComposerFocus");
        }
        return result;
    }

    private static IUIAutomationElement? SelectComposerFromCollection(
        IUIAutomation uia,
        IUIAutomationTreeWalker walker,
        IUIAutomationCacheRequest buttonNameCacheRequest,
        AppFocusTarget target,
        ComposerFocusProfile profile,
        IUIAutomationElementArray candidates,
        int maxCount,
        double maxContainerHeight,
        Func<bool> checkForeground,
        bool logCandidates,
        out int matchingControls,
        out bool ambiguous)
    {
        matchingControls = 0;
        ambiguous = false;
        int total = candidates.Length;

        if (profile.PreferStructuralEditRanking)
        {
            var validEdits = new List<(IUIAutomationElement Element, int ExplicitScore, int Width, double Bottom)>();
            var diagCandidates = logCandidates ? new List<(int Type, string AriaRole, bool Focusable, bool Editable, bool Excluded, int Width, double Bottom)>(4) : null;
            for (int index = 0; index < total && index < maxCount; index++)
            {
                if (!checkForeground()) break;
                var element = candidates.GetElement(index);
                if (element.CachedIsEnabled == 0 || element.CachedIsOffscreen != 0 || element.CachedIsPassword != 0)
                    continue;
                int type = element.CachedControlType;
                string ariaRole = element.CachedAriaRole ?? string.Empty;
                bool editable = IsEditableCached(element, type);
                string automationId = element.CachedAutomationId ?? string.Empty;
                string name = element.CachedName ?? string.Empty;
                string helpText = element.CachedHelpText ?? string.Empty;
                bool excluded = IsExcluded(Normalize(automationId)) || IsExcluded(Normalize(name)) ||
                    CustomIntegrationUiaMatcher.ContainsSensitiveTerms(helpText);
                var bounds = element.CachedBoundingRectangle;
                double bottom = bounds.IsEmpty ? double.NaN : bounds.Bottom;

                if (diagCandidates != null && diagCandidates.Count < 4)
                {
                    diagCandidates.Add((type, ariaRole, element.CachedIsKeyboardFocusable != 0, editable, excluded, bounds.Width, bottom));
                }

                bool isEditOrTextbox = type == UiaIds.ControlTypeEdit ||
                    (type is UiaIds.ControlTypeDocument or UiaIds.ControlTypeCustom && IsEditableAriaRole(ariaRole));
                if (!isEditOrTextbox || !editable || excluded)
                    continue;

                int explicitScore = AppIntegrationCatalog.ScoreComposer(profile, automationId, name, helpText);
                validEdits.Add((element, explicitScore, bounds.Width, bottom));
                matchingControls++;
                if (logCandidates && matchingControls <= 4)
                {
                    AppLogger.Info(
                        $"Application integration candidate: app={target.IntegrationId}, type={ControlTypeLogName(type)}, ariaRole={(string.IsNullOrWhiteSpace(ariaRole) ? "none" : ariaRole.Trim())}, focusable={element.CachedIsKeyboardFocusable != 0}, explicit={explicitScore > 0}, width={bounds.Width}, bottom={bottom}",
                        "AppComposerFocus");
                }
            }

            if (validEdits.Count == 0)
            {
                LogUnmatchedCandidates(target.IntegrationId, diagCandidates);
                return null;
            }
            TryGetWindowVerticalBounds(target.Window, out int wbTop, out int wbHeight);
            if (validEdits.Count == 1)
            {
                var single = validEdits[0];
                if (single.ExplicitScore > 0 ||
                    (profile.AllowLowerHalfWideFallback && IsLowerHalfWideBounds(single.Width, single.Bottom, wbTop, wbHeight)) ||
                    (profile.AdjacentButtonMode != ComposerAdjacentButtonMode.None &&
                     checkForeground() &&
                     HasComposerControls(uia, single.Element, walker, buttonNameCacheRequest, maxContainerHeight, profile.AdjacentButtonMode)))
                {
                    return single.Element;
                }
                LogUnmatchedCandidates(target.IntegrationId, diagCandidates);
                return null;
            }

            var scored = new List<WorkBuddyEditCandidate>(validEdits.Count);
            for (int i = 0; i < validEdits.Count; i++)
            {
                var entry = validEdits[i];
                bool hasButton = entry.ExplicitScore == 0 &&
                    profile.AdjacentButtonMode != ComposerAdjacentButtonMode.None &&
                    checkForeground() &&
                    HasComposerControls(uia, entry.Element, walker, buttonNameCacheRequest, maxContainerHeight, profile.AdjacentButtonMode);
                scored.Add(new WorkBuddyEditCandidate(i, entry.ExplicitScore > 0, hasButton, entry.Width, entry.Bottom));
            }

            int winnerIndex = SelectWorkBuddyCandidateIndex(scored, wbTop, wbHeight);
            if (winnerIndex >= 0)
                return validEdits[winnerIndex].Element;

            LogUnmatchedCandidates(target.IntegrationId, diagCandidates);
            return null;
        }

        IUIAutomationElement? composer = null;
        int bestScore = 0;
        List<(IUIAutomationElement Element, ChatGptEditCandidate Candidate)>? fallbackCandidates =
            profile.AllowLowerHalfWideFallback ? [] : null;
        var unmatchedDiagCandidates = logCandidates ? new List<(int Type, string AriaRole, bool Focusable, bool Editable, bool Excluded, int Width, double Bottom)>(4) : null;
        for (int index = 0; index < total && index < maxCount; index++)
        {
            if (!checkForeground()) break;
            var element = candidates.GetElement(index);
            if (element.CachedIsEnabled == 0 || element.CachedIsOffscreen != 0 || element.CachedIsPassword != 0)
                continue;
            int type = element.CachedControlType;
            string ariaRole = element.CachedAriaRole ?? string.Empty;
            bool editable = IsEditableCached(element, type);
            string automationId = element.CachedAutomationId ?? string.Empty;
            string name = element.CachedName ?? string.Empty;
            string helpText = element.CachedHelpText ?? string.Empty;
            bool excluded = IsExcluded(Normalize(automationId)) || IsExcluded(Normalize(name)) ||
                CustomIntegrationUiaMatcher.ContainsSensitiveTerms(helpText);
            var bounds = element.CachedBoundingRectangle;
            double bottom = bounds.IsEmpty ? double.NaN : bounds.Bottom;

            if (unmatchedDiagCandidates != null && unmatchedDiagCandidates.Count < 4)
            {
                unmatchedDiagCandidates.Add((type, ariaRole, element.CachedIsKeyboardFocusable != 0, editable, excluded, bounds.Width, bottom));
            }

            if (type != UiaIds.ControlTypeEdit && type != UiaIds.ControlTypeComboBox && !editable)
                continue;

            int score = AppIntegrationCatalog.ScoreComposer(profile, automationId, name, helpText);
            bool hasAdjacentButtons = false;
            if (score == 0 &&
                profile.AdjacentButtonMode != ComposerAdjacentButtonMode.None &&
                (type == UiaIds.ControlTypeEdit || IsEditableAriaRole(ariaRole)) &&
                !excluded)
            {
                hasAdjacentButtons = HasComposerControls(
                    uia, element, walker, buttonNameCacheRequest, maxContainerHeight, profile.AdjacentButtonMode);
                if (hasAdjacentButtons)
                    score = 1;
            }
            if (fallbackCandidates != null &&
                !excluded &&
                editable &&
                MatchesControlKind(type, profile.FallbackControlKinds))
            {
                fallbackCandidates.Add((element, new ChatGptEditCandidate(fallbackCandidates.Count, hasAdjacentButtons, bounds.Width, bounds.Bottom)));
            }
            if (score == 0) continue;

            matchingControls++;
            if (logCandidates && matchingControls <= 4)
            {
                AppLogger.Info($"Application integration candidate: app={target.IntegrationId}, type={ControlTypeLogName(type)}, ariaRole={(string.IsNullOrWhiteSpace(ariaRole) ? "none" : ariaRole.Trim())}, focusable={element.CachedIsKeyboardFocusable != 0}, score={score}", "AppComposerFocus");
            }
            if (!editable) continue;
            if (score > bestScore)
            {
                bestScore = score;
                composer = element;
                ambiguous = false;
            }
            else if (score == bestScore)
            {
                ambiguous = true;
            }
        }

        if (composer == null && !ambiguous && fallbackCandidates is { Count: > 0 })
        {
            TryGetWindowVerticalBounds(target.Window, out int windowTop, out int windowHeight);
            int fallbackIndex = SelectChatGptFallbackEditIndex(
                fallbackCandidates.Select(entry => entry.Candidate).ToList(),
                windowTop,
                windowHeight);
            if (fallbackIndex >= 0)
            {
                composer = fallbackCandidates[fallbackIndex].Element;
                matchingControls++;
            }
        }

        var selected = ambiguous ? null : composer;
        if (selected == null)
        {
            LogUnmatchedCandidates(target.IntegrationId, unmatchedDiagCandidates);
        }
        return selected;
    }

    private static bool MatchesControlKind(int uiaControlType, IReadOnlyList<ComposerControlKind> kinds)
    {
        for (int i = 0; i < kinds.Count; i++)
        {
            int expected = kinds[i] switch
            {
                ComposerControlKind.Edit => UiaIds.ControlTypeEdit,
                ComposerControlKind.ComboBox => UiaIds.ControlTypeComboBox,
                ComposerControlKind.Document => UiaIds.ControlTypeDocument,
                ComposerControlKind.Custom => UiaIds.ControlTypeCustom,
                _ => 0
            };
            if (expected == uiaControlType)
                return true;
        }
        return false;
    }

    private const int MinimumComposerWidth = 180;

    private static void TryGetWindowVerticalBounds(nint window, out int windowTop, out int windowHeight)
    {
        if (GetWindowRect(window, out var rect))
        {
            windowTop = rect.Top;
            windowHeight = rect.Bottom - rect.Top;
            return;
        }
        windowTop = 0;
        windowHeight = 0;
    }

    private static bool IsLowerHalfWideBounds(int width, double bottom, int windowTop, int windowHeight) =>
        windowHeight > 0 &&
        width >= MinimumComposerWidth &&
        !double.IsNaN(bottom) &&
        bottom > windowTop + windowHeight * 0.45;

    internal static int SelectChatGptFallbackEditIndex(
        IReadOnlyList<ChatGptEditCandidate> candidates,
        int windowTop,
        int windowHeight)
    {
        int bestIndex = -1;
        ChatGptEditCandidate best = default;
        for (int i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (!IsLowerHalfWideBounds(candidate.Width, candidate.Bottom, windowTop, windowHeight))
                continue;

            if (bestIndex < 0 ||
                (candidate.HasComposerButtons != best.HasComposerButtons
                    ? candidate.HasComposerButtons
                    : candidate.Bottom != best.Bottom
                        ? candidate.Bottom > best.Bottom
                        : candidate.Index > best.Index))
            {
                best = candidate;
                bestIndex = i;
            }
        }
        return bestIndex;
    }

    private static string ControlTypeLogName(int controlType) => controlType switch
    {
        UiaIds.ControlTypeEdit => "ControlType.Edit",
        UiaIds.ControlTypeComboBox => "ControlType.ComboBox",
        UiaIds.ControlTypeDocument => "ControlType.Document",
        UiaIds.ControlTypeCustom => "ControlType.Custom",
        _ => $"ControlType({controlType})"
    };

    internal static int SelectWorkBuddyCandidateIndex(
        IReadOnlyList<WorkBuddyEditCandidate> candidates,
        int windowTop,
        int windowHeight)
    {
        if (candidates.Count == 0) return -1;

        int bestIndex = -1;
        WorkBuddyEditCandidate best = default;
        for (int i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            bool eligible = candidate.HasExplicitScore ||
                candidate.HasComposerButton ||
                IsLowerHalfWideBounds(candidate.Width, candidate.Bottom, windowTop, windowHeight);
            if (!eligible) continue;

            if (bestIndex < 0 || IsBetterWorkBuddyCandidate(candidate, best))
            {
                best = candidate;
                bestIndex = i;
            }
        }
        return bestIndex;
    }

    private static bool IsBetterWorkBuddyCandidate(WorkBuddyEditCandidate candidate, WorkBuddyEditCandidate current)
    {
        if (candidate.HasExplicitScore != current.HasExplicitScore)
            return candidate.HasExplicitScore;
        if (candidate.HasComposerButton != current.HasComposerButton)
            return candidate.HasComposerButton;

        double candidateBottom = double.IsNaN(candidate.Bottom) ? double.MinValue : candidate.Bottom;
        double currentBottom = double.IsNaN(current.Bottom) ? double.MinValue : current.Bottom;
        if (!candidateBottom.Equals(currentBottom))
            return candidateBottom > currentBottom;

        return candidate.Index > current.Index;
    }

    private AppFocusResult? TryFocusCachedComposer(
        IUIAutomation uia,
        IUIAutomationCacheRequest candidateCacheRequest,
        AppFocusTarget target,
        Func<AppFocusResult?> checkTarget,
        Stopwatch elapsed,
        bool skipExistingInputCheck = false)
    {
        if (!TryGetCachedComposer(target, out var cached) || cached == null)
            return null;

        try
        {
            var updated = cached.BuildUpdatedCache(candidateCacheRequest);
            bool enabled = updated.CachedIsEnabled != 0;
            bool offscreen = updated.CachedIsOffscreen != 0;
            if (!enabled || offscreen)
            {
                AppLogger.Info(
                    $"Application integration cache evict: app={target.IntegrationId}, reason=validation, enabled={enabled}, offscreen={offscreen}, elapsedMs={elapsed.ElapsedMilliseconds}",
                    "AppComposerFocus");
                EvictCachedComposer(target);
                return null;
            }

            if (checkTarget() is { } beforeFocus)
            {
                AppLogger.Info(
                    $"Application integration cache stopped: app={target.IntegrationId}, stage=validate, result={beforeFocus}, elapsedMs={elapsed.ElapsedMilliseconds}",
                    "AppComposerFocus");
                return beforeFocus;
            }

            var focusResult = TryFocusElement(
                uia,
                candidateCacheRequest,
                target,
                updated,
                checkTarget,
                out string focusMethod,
                allowClickFallbackForAnyEditable: target.CustomTarget != null,
                skipExistingInputCheck: skipExistingInputCheck);
            if (focusResult is AppFocusResult.ComposerFocused or AppFocusResult.ExistingInput)
            {
                AppLogger.Info(
                    $"Application integration cache hit: app={target.IntegrationId}, method={focusMethod}, result={focusResult}, elapsedMs={elapsed.ElapsedMilliseconds}",
                    "AppComposerFocus");
                return focusResult;
            }

            if (focusResult is AppFocusResult.TimedOut or AppFocusResult.ForegroundChanged)
            {
                AppLogger.Info(
                    $"Application integration cache stopped: app={target.IntegrationId}, stage=focus, result={focusResult}, elapsedMs={elapsed.ElapsedMilliseconds}",
                    "AppComposerFocus");
                return focusResult;
            }

            AppLogger.Info(
                $"Application integration cache evict: app={target.IntegrationId}, reason=unconfirmed, elapsedMs={elapsed.ElapsedMilliseconds}",
                "AppComposerFocus");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or
            UnauthorizedAccessException or ArgumentException)
        {
            AppLogger.Info(
                $"Application integration cache evict: app={target.IntegrationId}, reason=exception, exType={ex.GetType().Name}, code=0x{ex.HResult:X8}, elapsedMs={elapsed.ElapsedMilliseconds}",
                "AppComposerFocus");
        }

        EvictCachedComposer(target);
        return null;
    }

    private static AppFocusResult TryFocusElement(
        IUIAutomation uia,
        IUIAutomationCacheRequest candidateCacheRequest,
        AppFocusTarget target,
        IUIAutomationElement composer,
        Func<AppFocusResult?> checkTarget,
        out string focusMethod,
        bool allowClickFallbackForAnyEditable = false,
        bool skipExistingInputCheck = false)
    {
        focusMethod = "none";
        if (checkTarget() is { } beforeFocus) return beforeFocus;
        if (!skipExistingInputCheck && HasEditableFocus(uia, candidateCacheRequest, out _))
        {
            focusMethod = "existingInput";
            return AppFocusResult.ExistingInput;
        }

        int? controlType = null;
        string? cachedAriaRole = null;
        try
        {
            controlType = composer.CachedControlType;
            try { cachedAriaRole = composer.CachedAriaRole; } catch (COMException) { }
            composer.SetFocus();
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (checkTarget() is { } afterFocus) return afterFocus;
                if (composer.CurrentHasKeyboardFocus != 0 || FocusIsWithin(uia, composer))
                {
                    focusMethod = "setFocus";
                    return AppFocusResult.ComposerFocused;
                }
                if (attempt < 2) Thread.Sleep(15);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or
            UnauthorizedAccessException or ArgumentException)
        {
            if (controlType == null)
            {
                return AppFocusResult.ComposerUnavailable;
            }
        }

        if (checkTarget() is { } beforeClick) return beforeClick;
        bool canClickFallback = controlType == UiaIds.ControlTypeEdit ||
            (controlType is UiaIds.ControlTypeDocument or UiaIds.ControlTypeCustom && IsEditableAriaRole(cachedAriaRole)) ||
            (allowClickFallbackForAnyEditable && controlType.HasValue && CustomIntegrationUiaMatcher.IsEditableControlType(controlType.Value));
        if (!canClickFallback)
            return AppFocusResult.ComposerUnavailable;

        if (!TryGetClickPointInWindow(composer, target.Window, out int clickX, out int clickY))
            return AppFocusResult.ComposerUnavailable;

        if (checkTarget() is { } beforeSendClick) return beforeSendClick;
        if (!skipExistingInputCheck && HasEditableFocus(uia, candidateCacheRequest, out _))
        {
            focusMethod = "existingInput";
            return AppFocusResult.ExistingInput;
        }

        if (!SendSyntheticLeftClickPreservingCursor(clickX, clickY))
            return AppFocusResult.ComposerUnavailable;

        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (checkTarget() is { } afterClick) return afterClick;
            bool confirmed = false;
            try
            {
                confirmed = composer.CurrentHasKeyboardFocus != 0 || FocusIsWithin(uia, composer);
            }
            catch (COMException)
            {
                // Re-rendered DOM element may go stale after click; fall back to focused-element check.
            }

            if (confirmed || HasEditableFocus(uia, candidateCacheRequest, out _))
            {
                focusMethod = "clickFallback";
                return AppFocusResult.ComposerFocused;
            }
            if (attempt < 3) Thread.Sleep(15);
        }

        return AppFocusResult.ComposerUnavailable;
    }

    private static bool TryGetClickPointInWindow(IUIAutomationElement composer, nint targetWindow, out int x, out int y)
    {
        try
        {
            composer.GetClickablePoint(out var clickable, out int gotClickable);
            if (gotClickable != 0 && IsPointInTargetWindow(clickable.X, clickable.Y, targetWindow))
            {
                x = clickable.X;
                y = clickable.Y;
                return true;
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            // Fall back to bounding rectangle center below.
        }

        try
        {
            var rect = composer.CachedBoundingRectangle;
            if (TryComputeClickPoint(rect.Left, rect.Top, rect.Width, rect.Height, out x, out y) &&
                IsPointInTargetWindow(x, y, targetWindow))
            {
                return true;
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            // Fall through.
        }

        x = 0;
        y = 0;
        return false;
    }

    private static bool IsPointInTargetWindow(int x, int y, nint targetWindow)
    {
        nint hwndAtPoint = WindowFromPoint(new POINT { X = x, Y = y });
        return hwndAtPoint != 0 && GetAncestor(hwndAtPoint, GaRoot) == targetWindow;
    }

    internal static bool TryComputeClickPoint(double left, double top, double width, double height, out int x, out int y)
    {
        if (!double.IsFinite(left) || !double.IsFinite(top) ||
            !double.IsFinite(width) || !double.IsFinite(height) ||
            width < 4 || height < 4)
        {
            x = 0;
            y = 0;
            return false;
        }

        x = (int)Math.Round(left + width / 2.0);
        y = (int)Math.Round(top + height / 2.0);
        return true;
    }

    private static bool SendSyntheticLeftClickPreservingCursor(int x, int y)
    {
        bool hasSavedCursor = GetCursorPos(out var savedCursor);
        try
        {
            if (!SetCursorPos(x, y)) return false;

            var inputs = new[]
            {
                new INPUT
                {
                    type = NativeInputSender.INPUT_MOUSE,
                    u = new InputUnion
                    {
                        mi = new MOUSEINPUT
                        {
                            dwFlags = MouseEventFLeftDown,
                            dwExtraInfo = NativeInputSender.SyntheticEventMarker
                        }
                    }
                },
                new INPUT
                {
                    type = NativeInputSender.INPUT_MOUSE,
                    u = new InputUnion
                    {
                        mi = new MOUSEINPUT
                        {
                            dwFlags = MouseEventFLeftUp,
                            dwExtraInfo = NativeInputSender.SyntheticEventMarker
                        }
                    }
                }
            };
            return NativeInputSender.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == inputs.Length;
        }
        finally
        {
            if (hasSavedCursor)
            {
                SetCursorPos(savedCursor.X, savedCursor.Y);
            }
        }
    }

    internal static string GetComposerCacheKey(AppFocusTarget target) =>
        target.CustomTarget is { } custom
            ? $"{target.IntegrationId}:custom:{custom.Kind}:{custom.CapturedAtUtc.UtcTicks}"
            : target.IntegrationId;

    private bool TryGetCachedComposer(AppFocusTarget target, out IUIAutomationElement? element)
    {
        string cacheKey = GetComposerCacheKey(target);
        lock (_cacheLock)
        {
            if (_composerCache.TryGetValue((target.Window, target.ProcessId), out var entry) &&
                string.Equals(entry.IntegrationId, cacheKey, StringComparison.Ordinal))
            {
                element = entry.Element;
                return true;
            }
            element = null;
            return false;
        }
    }

    private void StoreCachedComposer(AppFocusTarget target, IUIAutomationElement element)
    {
        string cacheKey = GetComposerCacheKey(target);
        lock (_cacheLock)
        {
            if (_composerCache.Count >= MaxCachedWindows)
            {
                _composerCache.Clear();
            }
            _composerCache[(target.Window, target.ProcessId)] = (element, cacheKey);
        }
    }

    private void EvictCachedComposer(AppFocusTarget target)
    {
        lock (_cacheLock)
        {
            _composerCache.Remove((target.Window, target.ProcessId));
            _coordinateFallbackCache.Remove((target.Window, target.ProcessId));
        }
    }

    private bool TryHasCachedCoordinateFallback(AppFocusTarget target)
    {
        lock (_cacheLock)
        {
            return _coordinateFallbackCache.TryGetValue((target.Window, target.ProcessId), out string? integrationId) &&
                string.Equals(integrationId, target.IntegrationId, StringComparison.Ordinal);
        }
    }

    private void StoreCachedCoordinateFallback(AppFocusTarget target)
    {
        lock (_cacheLock)
        {
            if (_coordinateFallbackCache.Count >= MaxCachedWindows)
            {
                _coordinateFallbackCache.Clear();
            }
            _coordinateFallbackCache[(target.Window, target.ProcessId)] = target.IntegrationId;
        }
    }

    private void EvictCachedCoordinateFallback(AppFocusTarget target)
    {
        lock (_cacheLock)
        {
            _coordinateFallbackCache.Remove((target.Window, target.ProcessId));
        }
    }

    private void CacheExistingFocusIfComposer(AppFocusTarget target, IUIAutomationElement? focusedElement)
    {
        if (focusedElement == null || target.CustomTarget != null) return;
        try
        {
            if ((uint)focusedElement.CachedProcessId != target.ProcessId || focusedElement.CachedIsPassword != 0)
                return;
            string automationId = focusedElement.CachedAutomationId ?? string.Empty;
            string name = focusedElement.CachedName ?? string.Empty;
            if (IsExcluded(Normalize(automationId)) || IsExcluded(Normalize(name)))
                return;
            StoreCachedComposer(target, focusedElement);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or
            UnauthorizedAccessException or ArgumentException)
        {
            // Best-effort cache warm; never fail ExistingInput.
        }
    }

    private static bool FocusIsWithin(IUIAutomation uia, IUIAutomationElement composer)
    {
        var focus = uia.GetFocusedElement();
        var walker = uia.RawViewWalker;
        for (int depth = 0; focus != null && depth < 8; depth++)
        {
            if (uia.CompareElements(focus, composer) != 0) return true;
            focus = walker.GetParentElement(focus);
        }
        return false;
    }

    private static bool HasEditableFocus(
        IUIAutomation uia,
        IUIAutomationCacheRequest candidateCacheRequest,
        out IUIAutomationElement? focusedElement)
    {
        var focused = uia.GetFocusedElementBuildCache(candidateCacheRequest);
        if (focused != null && focused.CachedIsEnabled != 0)
        {
            int type = focused.CachedControlType;
            if (IsPotentialInput(type) && IsEditableCached(focused, type))
            {
                focusedElement = focused;
                return true;
            }
        }
        focusedElement = null;
        return false;
    }

    private static bool IsPotentialInput(int controlType) =>
        controlType == UiaIds.ControlTypeEdit ||
        controlType == UiaIds.ControlTypeDocument ||
        controlType == UiaIds.ControlTypeCustom ||
        controlType == UiaIds.ControlTypeComboBox;

    internal static bool IsEditableAriaRole(string? ariaRole)
    {
        string? trimmed = ariaRole?.Trim();
        return !string.IsNullOrEmpty(trimmed) &&
               (string.Equals(trimmed, "textbox", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "searchbox", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(trimmed, "combobox", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsUnreadableContainerControlType(int? controlType) =>
        controlType is null or 0 or UiaIds.ControlTypeWindow or UiaIds.ControlTypePane or
            UiaIds.ControlTypeGroup or UiaIds.ControlTypeCustom;

    private static void LogUnmatchedCandidates(
        string integrationId,
        List<(int Type, string AriaRole, bool Focusable, bool Editable, bool Excluded, int Width, double Bottom)>? candidates)
    {
        if (candidates == null || candidates.Count == 0)
            return;

        foreach (var candidate in candidates)
        {
            string role = string.IsNullOrWhiteSpace(candidate.AriaRole) ? "none" : candidate.AriaRole.Trim();
            AppLogger.Info(
                $"Application integration unmatched candidate: app={integrationId}, type={ControlTypeLogName(candidate.Type)}, ariaRole={role}, focusable={candidate.Focusable}, editable={candidate.Editable}, excluded={candidate.Excluded}, width={candidate.Width}, bottom={candidate.Bottom}",
                "AppComposerFocus");
        }
    }

    private AppFocusResult FocusBuiltInCoordinateFallback(
        IUIAutomation uia,
        IUIAutomationCacheRequest candidateCacheRequest,
        AppFocusTarget target,
        ComposerCoordinateFallback fallback,
        Func<AppFocusResult?> checkTarget,
        Stopwatch elapsed,
        bool skipExistingInputCheck)
    {
        return FocusBuiltInCoordinateFallbackCore(
            target.IntegrationId,
            fallback,
            checkTarget,
            elapsed,
            skipExistingInputCheck,
            isEligibleWindow: () => IsEligibleBuiltInCoordinateWindow(target.Window),
            tryGetWindowRect: () =>
            {
                if (!GetWindowRect(target.Window, out var r))
                    return null;
                return (r.Left, r.Top, r.Right, r.Bottom);
            },
            getDpiScale: () => GetWindowDpiScale(target.Window),
            isPointInTargetWindow: (x, y) => IsPointInTargetWindow(x, y, target.Window),
            isClickPointPermitted: (x, y) => IsBuiltInCoordinateClickPointPermitted(uia, target.IntegrationId, x, y),
            hasEditableFocus: () =>
                (HasEditableFocus(uia, candidateCacheRequest, out var focused) && !IsFocusedElementExcluded(focused)) ||
                HasCustomAriaEditableFocus(uia),
            sendClick: SendSyntheticLeftClickPreservingCursor,
            readFocusedElementInfo: () => ReadFocusedElementInfo(uia),
            isTargetForeground: () => IsForeground(target),
            sleepMs: Thread.Sleep);
    }

    internal static AppFocusResult FocusBuiltInCoordinateFallbackCore(
        string integrationId,
        ComposerCoordinateFallback fallback,
        Func<AppFocusResult?> checkTarget,
        Stopwatch elapsed,
        bool skipExistingInputCheck,
        Func<bool> isEligibleWindow,
        Func<(int Left, int Top, int Right, int Bottom)?> tryGetWindowRect,
        Func<double> getDpiScale,
        Func<int, int, bool> isPointInTargetWindow,
        Func<int, int, (bool Permitted, int? HitType)> isClickPointPermitted,
        Func<bool> hasEditableFocus,
        Func<int, int, bool> sendClick,
        Func<(int? ControlType, bool IsExcludedOrSensitive)> readFocusedElementInfo,
        Func<bool> isTargetForeground,
        Action<int> sleepMs)
    {
        if (checkTarget() is { } before)
            return before;

        if (!isEligibleWindow())
        {
            AppLogger.Info(
                $"Application integration coordinate fallback skipped: app={integrationId}, reason=ineligible_window, elapsedMs={elapsed.ElapsedMilliseconds}",
                "AppComposerFocus");
            return AppFocusResult.ComposerUnavailable;
        }

        if (tryGetWindowRect() is not { } rect)
            return AppFocusResult.ComposerUnavailable;

        if (!fallback.TryComputeFocusPoint(rect.Left, rect.Top, rect.Right, rect.Bottom, getDpiScale(), out int clickX, out int clickY))
        {
            AppLogger.Info(
                $"Application integration coordinate fallback skipped: app={integrationId}, reason=window_too_small, winW={rect.Right - rect.Left}, winH={rect.Bottom - rect.Top}, elapsedMs={elapsed.ElapsedMilliseconds}",
                "AppComposerFocus");
            return AppFocusResult.ComposerUnavailable;
        }

        if (!isPointInTargetWindow(clickX, clickY))
        {
            AppLogger.Info(
                $"Application integration coordinate fallback skipped: app={integrationId}, reason=occluded_or_outside, pt=({clickX},{clickY}), elapsedMs={elapsed.ElapsedMilliseconds}",
                "AppComposerFocus");
            return AppFocusResult.ComposerUnavailable;
        }

        var (permitted, hitType) = isClickPointPermitted(clickX, clickY);
        if (!permitted)
            return AppFocusResult.ComposerUnavailable;

        if (checkTarget() is { } beforeClick)
            return beforeClick;

        if (!skipExistingInputCheck && hasEditableFocus())
            return AppFocusResult.ExistingInput;

        if (!sendClick(clickX, clickY))
            return AppFocusResult.ComposerUnavailable;

        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (checkTarget() is { } afterClick)
                return afterClick;

            if (hasEditableFocus())
            {
                AppLogger.Info(
                    $"Application integration focused: app={integrationId}, method=coordinateFallback, confirm=editable_focus, pt=({clickX},{clickY}), elapsedMs={elapsed.ElapsedMilliseconds}",
                    "AppComposerFocus");
                return AppFocusResult.ComposerFocused;
            }

            if (attempt < 3)
                sleepMs(15);
        }

        var info = readFocusedElementInfo();
        if (isTargetForeground() && !info.IsExcludedOrSensitive && IsUnreadableContainerControlType(info.ControlType))
        {
            AppLogger.Info(
                $"Application integration focused: app={integrationId}, method=coordinateFallback, confirm=skipped_uia_unreadable, hitType={hitType?.ToString() ?? "none"}, focusedType={info.ControlType?.ToString() ?? "none"}, pt=({clickX},{clickY}), elapsedMs={elapsed.ElapsedMilliseconds}",
                "AppComposerFocus");
            return AppFocusResult.ComposerFocused;
        }

        AppLogger.Info(
            $"Application integration coordinate fallback unconfirmed: app={integrationId}, hitType={hitType?.ToString() ?? "none"}, focusedType={info.ControlType?.ToString() ?? "none"}, excluded={info.IsExcludedOrSensitive}, pt=({clickX},{clickY}), elapsedMs={elapsed.ElapsedMilliseconds}",
            "AppComposerFocus");
        return AppFocusResult.ComposerUnavailable;
    }

    private static bool IsEligibleBuiltInCoordinateWindow(nint hwnd)
    {
        var className = new StringBuilder(64);
        if (GetClassName(hwnd, className, className.Capacity) > 0 &&
            string.Equals(className.ToString(), "#32770", StringComparison.Ordinal))
        {
            return false;
        }

        int exStyle = GetWindowLong(hwnd, GwlExStyle);
        return (exStyle & (WsExToolWindow | WsExDlgModalFrame)) == 0;
    }

    private static double GetWindowDpiScale(nint hwnd)
    {
        try
        {
            uint dpi = GetDpiForWindow(hwnd);
            return dpi > 0 ? dpi / 96.0 : 1.0;
        }
        catch (EntryPointNotFoundException)
        {
            return 1.0;
        }
    }

    private static (bool Permitted, int? HitType) IsBuiltInCoordinateClickPointPermitted(IUIAutomation uia, string integrationId, int x, int y)
    {
        int? hitType = null;
        try
        {
            var hit = uia.ElementFromPoint(new NativePoint { X = x, Y = y });
            if (hit != null)
            {
                bool isPassword = hit.CurrentIsPassword != 0;
                hitType = hit.CurrentControlType;
                string autoId = hit.CurrentAutomationId ?? string.Empty;
                string name = hit.CurrentName ?? string.Empty;
                string helpText = hit.CurrentHelpText ?? string.Empty;
                string ariaRole = hit.CurrentAriaRole ?? string.Empty;
                if (!CustomIntegrationUiaMatcher.PermitsCoordinateFallbackClick(
                        hitType, isPassword, autoId, name, helpText, ariaRole) ||
                    IsExcluded(Normalize(autoId)) ||
                    IsExcluded(Normalize(name)))
                {
                    AppLogger.Info(
                        $"Application integration coordinate fallback blocked by hit test: app={integrationId}, hitType={hitType}, isPassword={isPassword}",
                        "AppComposerFocus");
                    return (false, hitType);
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
        {
            // Non-UIA or unresponsive provider is expected for self-drawn surfaces; proceed with click.
        }
        return (true, hitType);
    }

    private static (int? ControlType, bool IsExcludedOrSensitive) ReadFocusedElementInfo(IUIAutomation uia)
    {
        try
        {
            var focused = uia.GetFocusedElement();
            if (focused == null)
                return (null, false);

            int controlType = focused.CurrentControlType;
            bool isPassword = focused.CurrentIsPassword != 0;
            string autoId = focused.CurrentAutomationId ?? string.Empty;
            string name = focused.CurrentName ?? string.Empty;
            string helpText = focused.CurrentHelpText ?? string.Empty;
            string ariaRole = focused.CurrentAriaRole ?? string.Empty;
            bool excludedOrSensitive = isPassword ||
                IsExcluded(Normalize(autoId)) ||
                IsExcluded(Normalize(name)) ||
                CustomIntegrationUiaMatcher.ContainsSensitiveTerms(autoId, name, helpText, ariaRole);
            return (controlType, excludedOrSensitive);
        }
        catch (COMException)
        {
            return (null, false);
        }
    }

    private static bool IsFocusedElementExcluded(IUIAutomationElement? focused)
    {
        if (focused == null)
            return false;

        try
        {
            if (focused.CachedIsPassword != 0)
                return true;

            string autoId = focused.CachedAutomationId ?? string.Empty;
            string name = focused.CachedName ?? string.Empty;
            string helpText = focused.CachedHelpText ?? string.Empty;
            string ariaRole = focused.CachedAriaRole ?? string.Empty;
            return IsExcluded(Normalize(autoId)) ||
                IsExcluded(Normalize(name)) ||
                CustomIntegrationUiaMatcher.ContainsSensitiveTerms(autoId, name, helpText, ariaRole);
        }
        catch (COMException)
        {
            return false;
        }
    }

    private static bool IsEditableCached(IUIAutomationElement element, int controlType)
    {
        try
        {
            if (element.GetCachedPattern(UiaIds.PatternValue) is IUIAutomationValuePattern value)
                return value.CachedIsReadOnly == 0;
        }
        catch (COMException)
        {
            // Provider does not implement ValuePattern; fall back to Edit / ARIA editable role checks below.
        }

        if (controlType == UiaIds.ControlTypeEdit)
            return true;

        if (controlType is UiaIds.ControlTypeCustom or UiaIds.ControlTypeDocument)
        {
            try
            {
                return element.CachedIsKeyboardFocusable != 0 && IsEditableAriaRole(element.CachedAriaRole);
            }
            catch (COMException)
            {
                return false;
            }
        }

        return false;
    }

    private static double GetMaxComposerContainerHeight(nint window) =>
        GetWindowRect(window, out var rect) && (rect.Bottom - rect.Top) > 0
            ? (rect.Bottom - rect.Top) * 0.45
            : 360;

    internal static bool IsButtonAdjacentToEditor(NativeRect editorBounds, NativeRect buttonBounds)
    {
        if (editorBounds.IsEmpty || buttonBounds.IsEmpty)
            return false;

        bool horizontallyNear =
            buttonBounds.Right >= editorBounds.Left - AdjacentButtonHorizontalMarginPx &&
            buttonBounds.Left <= editorBounds.Right + AdjacentButtonHorizontalMarginPx;
        bool verticallyNear =
            buttonBounds.Top <= editorBounds.Bottom + AdjacentButtonVerticalBelowMarginPx &&
            buttonBounds.Bottom >= editorBounds.Top - AdjacentButtonVerticalAboveMarginPx;
        return horizontallyNear && verticallyNear;
    }

    private static bool HasComposerControls(
        IUIAutomation uia,
        IUIAutomationElement editor,
        IUIAutomationTreeWalker walker,
        IUIAutomationCacheRequest buttonNameCacheRequest,
        double maxContainerHeight,
        ComposerAdjacentButtonMode mode)
    {
        var editorBounds = editor.CachedBoundingRectangle;
        var container = editor;
        for (int depth = 0; depth < 4; depth++)
        {
            container = walker.GetParentElement(container);
            if (container == null) return false;

            int containerType = container.CurrentControlType;
            if (containerType == UiaIds.ControlTypeWindow || containerType == UiaIds.ControlTypeDocument)
                return false;

            var bounds = container.CurrentBoundingRectangle;
            if (bounds.IsEmpty || bounds.Height <= 0)
                return false;

            // Chromium flattens intermediate wrapper divs in ControlView, so the
            // nearest ancestor can be a tall content pane; filter by button proximity
            // in that case rather than walking into unrelated sidebar/chat regions.
            bool requireProximity = bounds.Height > maxContainerHeight;
            if (ContainsComposerButtons(uia, container, UiaIds.TreeScopeChildren, buttonNameCacheRequest, mode, editorBounds, requireProximity) ||
                ContainsComposerButtons(uia, container, UiaIds.TreeScopeDescendants, buttonNameCacheRequest, mode, editorBounds, requireProximity))
            {
                return true;
            }

            if (requireProximity)
                return false;
        }
        return false;
    }

    private static bool ContainsComposerButtons(
        IUIAutomation uia,
        IUIAutomationElement container,
        int scope,
        IUIAutomationCacheRequest buttonNameCacheRequest,
        ComposerAdjacentButtonMode mode,
        NativeRect editorBounds,
        bool requireProximity)
    {
        var buttonCond = uia.CreatePropertyCondition(UiaIds.PropertyControlType, UiaIds.ControlTypeButton);
        var buttons = container.FindAllBuildCache(scope, buttonCond, buttonNameCacheRequest);
        int total = buttons.Length;
        var names = new List<string>(Math.Min(total, MaxComposerButtonsToInspect));

        void CollectButton(int index)
        {
            var button = buttons.GetElement(index);
            if (!requireProximity || IsButtonAdjacentToEditor(editorBounds, button.CachedBoundingRectangle))
            {
                names.Add(button.CachedName ?? string.Empty);
            }
        }

        if (total <= MaxComposerButtonsToInspect)
        {
            for (int i = 0; i < total; i++)
                CollectButton(i);
        }
        else
        {
            for (int i = 0; i < LeadingButtonsToInspectWhenTruncated; i++)
                CollectButton(i);
            int tailStart = total - (MaxComposerButtonsToInspect - LeadingButtonsToInspectWhenTruncated);
            for (int i = tailStart; i < total; i++)
                CollectButton(i);
        }

        return AppIntegrationCatalog.MatchesAdjacentButtons(mode, names);
    }

    private static string Normalize(string text) => AppIntegrationCatalog.Normalize(text);

    private static bool IsExcluded(string text) => AppIntegrationCatalog.IsExcluded(text);

    private const uint GaRoot = 2;
    private const uint MouseEventFLeftDown = 0x0002;
    private const uint MouseEventFLeftUp = 0x0004;
    private const int GwlExStyle = -20;
    private const int WsExDlgModalFrame = 0x00000001;
    private const int WsExToolWindow = 0x00000080;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint gaFlags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(nint hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hWnd);
}
