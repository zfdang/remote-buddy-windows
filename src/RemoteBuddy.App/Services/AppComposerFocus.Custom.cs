// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Integrations;

namespace RemoteBuddy.App.Services;

internal sealed partial class AppComposerFocus
{
    private const int MaxCustomCandidates = 180;
    private const int LeadingCustomCandidatesWhenTruncated = 60;
    private const int MaxCustomAncestorDepth = 6;

    public async Task<AppFocusResult> TestFocusCustomIntegrationAsync(
        AppIntegrationEntry entry,
        CancellationToken cancellationToken)
    {
        if (entry == null || entry.CustomFocusTarget?.IsValid != true)
            return AppFocusResult.ComposerUnavailable;

        AppLogger.Info(
            $"Custom integration test start: app={entry.DisplayName}, id={entry.Id}, kind={entry.CustomFocusTarget.Kind}",
            "AppComposerFocus");

        if (!WindowsApplicationLauncher.LaunchOrActivateIntegrationEntry(entry, strictRecordedTarget: true, showFailure: _ => { }))
        {
            AppLogger.Info(
                $"Custom integration test failed to launch/activate: app={entry.DisplayName}",
                "AppComposerFocus");
            return AppFocusResult.ComposerUnavailable;
        }

        AppFocusTarget? matchedTarget = null;
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromMilliseconds(4000))
        {
            cancellationToken.ThrowIfCancellationRequested();

            nint window = GetForegroundWindow();
            if (window != 0 &&
                GetWindowThreadProcessId(window, out uint pid) != 0 &&
                pid != (uint)Environment.ProcessId)
            {
                string? exePath = ForegroundApplication.ReadExecutablePath(pid);
                string? pfn = ForegroundApplication.TryReadPackageFamilyName(pid);
                string? procName = null;
                try
                {
                    using var proc = Process.GetProcessById((int)pid);
                    procName = proc.ProcessName;
                }
                catch { }

                if (entry.MatchesApplication(procName, exePath, pfn) &&
                    entry.CustomFocusTarget.MatchesProcessName(procName, exePath))
                {
                    matchedTarget = new AppFocusTarget(window, pid, entry.Id, entry.DisplayName, entry.CustomFocusTarget.Clone());
                    break;
                }
            }

            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }

        if (matchedTarget is not { } target)
        {
            AppLogger.Info(
                $"Custom integration test timed out waiting for foreground window: app={entry.DisplayName}",
                "AppComposerFocus");
            return AppFocusResult.ForegroundChanged;
        }

        await Task.Delay(120, cancellationToken).ConfigureAwait(false);
        EvictCachedComposer(target);
        return await FocusAsync(target, () => true, cancellationToken, skipExistingInputCheck: true).ConfigureAwait(false);
    }

    private AppFocusResult FocusCustomIntegration(
        IUIAutomation uia,
        IUIAutomationCacheRequest standardCacheRequest,
        AppFocusTarget target,
        string displayName,
        CustomIntegrationInputTarget inputTarget,
        Func<AppFocusResult?> checkTarget,
        Stopwatch elapsed,
        bool skipExistingInputCheck = false)
    {
        if (!inputTarget.IsValid)
            return AppFocusResult.ComposerUnavailable;

        if (inputTarget.Kind == CustomIntegrationTargetKind.UiAutomation &&
            inputTarget.UiAutomation is { } uiaTarget)
        {
            if (TryFocusCachedComposer(uia, standardCacheRequest, target, checkTarget, elapsed, skipExistingInputCheck) is { } cachedResult)
                return cachedResult;

            var uiaResult = FocusCustomByUiAutomation(
                uia,
                standardCacheRequest,
                target,
                displayName,
                uiaTarget,
                checkTarget,
                elapsed,
                skipExistingInputCheck);

            if (uiaResult is AppFocusResult.ComposerFocused or AppFocusResult.ExistingInput or
                AppFocusResult.ForegroundChanged or AppFocusResult.TimedOut)
            {
                return uiaResult;
            }

            if (inputTarget.Coordinate is { } fallbackCoord)
            {
                AppLogger.Info(
                    $"Custom integration UIA match failed, falling back to window coordinate: app={displayName}, elapsedMs={elapsed.ElapsedMilliseconds}",
                    "AppComposerFocus");
                return FocusCustomByCoordinate(
                    uia,
                    standardCacheRequest,
                    target,
                    displayName,
                    fallbackCoord,
                    checkTarget,
                    elapsed,
                    isFallback: true);
            }

            return AppFocusResult.ComposerUnavailable;
        }

        if (inputTarget.Kind == CustomIntegrationTargetKind.WindowCoordinate &&
            inputTarget.Coordinate is { } coordTarget)
        {
            return FocusCustomByCoordinate(
                uia,
                standardCacheRequest,
                target,
                displayName,
                coordTarget,
                checkTarget,
                elapsed,
                isFallback: false);
        }

        return AppFocusResult.ComposerUnavailable;
    }

    private AppFocusResult FocusCustomByUiAutomation(
        IUIAutomation uia,
        IUIAutomationCacheRequest standardCacheRequest,
        AppFocusTarget target,
        string displayName,
        CustomIntegrationUiaTarget uiaTarget,
        Func<AppFocusResult?> checkTarget,
        Stopwatch elapsed,
        bool skipExistingInputCheck = false)
    {
        if (!GetWindowRect(target.Window, out var windowRect))
            return AppFocusResult.ComposerUnavailable;

        var customCacheRequest = CreateCustomCandidateCacheRequest(uia);
        var root = uia.ElementFromHandle(target.Window);
        var condition = BuildCustomTargetCondition(uia, uiaTarget.ControlType);
        var elements = root.FindAllBuildCache(UiaIds.TreeScopeDescendants, condition, customCacheRequest);

        int total = elements?.Length ?? 0;
        var indices = BuildCandidateScanIndices(total, MaxCustomCandidates);
        var matchedElements = new List<IUIAutomationElement>();
        var candidates = new List<CustomIntegrationUiaCandidate>();
        var walker = uia.ControlViewWalker;
        int ancestorWalks = 0;

        foreach (int i in indices)
        {
            if (checkTarget() is { } duringScan)
                return duringScan;

            var el = elements!.GetElement(i);
            int controlType = el.CachedControlType;
            bool isEnabled = el.CachedIsEnabled != 0;
            bool isOffscreen = el.CachedIsOffscreen != 0;
            bool isPassword = el.CachedIsPassword != 0;
            if (IsReadOnlyCached(el))
                continue;

            string? automationId = el.CachedAutomationId;
            string? name = el.CachedName;
            string? helpText = el.CachedHelpText;
            string? className = el.CachedClassName;
            string? ariaRole = el.CachedAriaRole;
            var bounds = el.CachedBoundingRectangle;
            var frame = NormalizedAccessibilityFrame.TryFromBounds(
                bounds.Left, bounds.Top, bounds.Right, bounds.Bottom,
                windowRect.Left, windowRect.Top, windowRect.Right, windowRect.Bottom);

            if (!CustomIntegrationUiaMatcher.PassesCachedPreFilter(
                    uiaTarget,
                    controlType,
                    automationId,
                    name,
                    helpText,
                    className,
                    ariaRole,
                    frame,
                    isEnabled,
                    isOffscreen,
                    isPassword))
            {
                continue;
            }

            ancestorWalks++;
            var (ancestors, context) = ReadCustomAncestorContext(walker, el, MaxCustomAncestorDepth);
            candidates.Add(new CustomIntegrationUiaCandidate(
                ControlType: controlType,
                LocalizedControlType: el.CachedLocalizedControlType,
                AutomationId: automationId,
                Name: name,
                HelpText: helpText,
                ClassName: className,
                AriaRole: ariaRole,
                Context: context,
                AncestorControlTypes: ancestors,
                NormalizedFrame: frame,
                IsEnabled: isEnabled,
                IsOffscreen: isOffscreen,
                IsPassword: isPassword));
            matchedElements.Add(el);
        }

        if (checkTarget() is { } afterScan)
            return afterScan;

        int bestIndex = CustomIntegrationUiaMatcher.SelectBestCandidateIndex(uiaTarget, candidates, out int bestScore);
        if (bestIndex < 0)
        {
            AppLogger.Info(
                $"Custom integration UIA search unmatched: app={displayName}, scanned={indices.Count}, total={total}, prefiltered={ancestorWalks}, targetType={uiaTarget.ControlType}, elapsedMs={elapsed.ElapsedMilliseconds}",
                "AppComposerFocus");
            return AppFocusResult.ComposerUnavailable;
        }

        var winner = matchedElements[bestIndex];
        var focusResult = TryFocusElement(
            uia,
            standardCacheRequest,
            target,
            winner,
            checkTarget,
            out string focusMethod,
            allowClickFallbackForAnyEditable: true,
            skipExistingInputCheck: skipExistingInputCheck);
        if (focusResult is AppFocusResult.ComposerFocused or AppFocusResult.ExistingInput)
        {
            StoreCachedComposer(target, winner);
        }

        AppLogger.Info(
            $"Custom integration UIA focus: app={displayName}, score={bestScore}, method={focusMethod}, result={focusResult}, elapsedMs={elapsed.ElapsedMilliseconds}",
            "AppComposerFocus");
        return focusResult;
    }

    private AppFocusResult FocusCustomByCoordinate(
        IUIAutomation uia,
        IUIAutomationCacheRequest standardCacheRequest,
        AppFocusTarget target,
        string displayName,
        CustomIntegrationCoordinateTarget coordTarget,
        Func<AppFocusResult?> checkTarget,
        Stopwatch elapsed,
        bool isFallback)
    {
        return FocusCustomByCoordinateCore(
            displayName,
            coordTarget,
            checkTarget,
            elapsed,
            isFallback,
            tryGetWindowRect: () =>
            {
                if (!GetWindowRect(target.Window, out var r))
                    return null;
                return (r.Left, r.Top, r.Right, r.Bottom);
            },
            isPointInTargetWindow: (x, y) => IsPointInTargetWindow(x, y, target.Window),
            isClickPointPermitted: (x, y) =>
            {
                // Best-effort UIA safety check so coordinate clicks never target password or sensitive fields.
                try
                {
                    var hit = uia.ElementFromPoint(new NativePoint { X = x, Y = y });
                    if (hit != null)
                    {
                        bool isPassword = hit.CurrentIsPassword != 0;
                        int hitType = hit.CurrentControlType;
                        if (!CustomIntegrationUiaMatcher.PermitsCoordinateFallbackClick(
                                hitType,
                                isPassword,
                                hit.CurrentAutomationId,
                                hit.CurrentName,
                                hit.CurrentHelpText,
                                hit.CurrentAriaRole))
                        {
                            AppLogger.Info(
                                $"Custom integration coordinate blocked by sensitive field check: app={displayName}, hitType={hitType}, isPassword={isPassword}",
                                "AppComposerFocus");
                            return false;
                        }
                    }
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException)
                {
                    // Non-UIA or unresponsive provider is expected for coordinate targets; proceed with click.
                }
                return true;
            },
            sendClick: SendSyntheticLeftClickPreservingCursor,
            hasEditableFocus: () => HasEditableFocus(uia, standardCacheRequest, out _) || HasCustomAriaEditableFocus(uia),
            isTargetForeground: () => IsForeground(target),
            sleepMs: Thread.Sleep);
    }

    internal static AppFocusResult FocusCustomByCoordinateCore(
        string displayName,
        CustomIntegrationCoordinateTarget coordTarget,
        Func<AppFocusResult?> checkTarget,
        Stopwatch elapsed,
        bool isFallback,
        Func<(int Left, int Top, int Right, int Bottom)?> tryGetWindowRect,
        Func<int, int, bool> isPointInTargetWindow,
        Func<int, int, bool> isClickPointPermitted,
        Func<int, int, bool> sendClick,
        Func<bool> hasEditableFocus,
        Func<bool> isTargetForeground,
        Action<int> sleepMs)
    {
        if (checkTarget() is { } beforeCoord)
            return beforeCoord;

        if (tryGetWindowRect() is not { } rect)
            return AppFocusResult.ComposerUnavailable;

        if (!coordTarget.TryComputeFocusPoint(rect.Left, rect.Top, rect.Right, rect.Bottom, out int clickX, out int clickY))
        {
            AppLogger.Info(
                $"Custom integration coordinate rejected (window too small): app={displayName}, winW={rect.Right - rect.Left}, winH={rect.Bottom - rect.Top}",
                "AppComposerFocus");
            return AppFocusResult.ComposerUnavailable;
        }

        if (!isPointInTargetWindow(clickX, clickY))
        {
            AppLogger.Info(
                $"Custom integration coordinate occluded or outside target window: app={displayName}, pt=({clickX},{clickY})",
                "AppComposerFocus");
            return AppFocusResult.ComposerUnavailable;
        }

        if (!isClickPointPermitted(clickX, clickY))
            return AppFocusResult.ComposerUnavailable;

        if (checkTarget() is { } beforeClick)
            return beforeClick;

        if (!sendClick(clickX, clickY))
            return AppFocusResult.ComposerUnavailable;

        for (int attempt = 0; attempt < 4; attempt++)
        {
            if (checkTarget() is { } afterClick)
                return afterClick;

            if (hasEditableFocus())
            {
                AppLogger.Info(
                    $"Custom integration coordinate focused (verified editable): app={displayName}, fallback={isFallback}, pt=({clickX},{clickY}), elapsedMs={elapsed.ElapsedMilliseconds}",
                    "AppComposerFocus");
                return AppFocusResult.ComposerFocused;
            }

            if (attempt < 3)
                sleepMs(15);
        }

        // For explicit WindowCoordinate targets (e.g., custom-drawn/Canvas/Electron without UIA),
        // the click itself is the best-effort focus action as long as the target window remains foreground.
        if (!isFallback && isTargetForeground())
        {
            AppLogger.Info(
                $"Custom integration coordinate clicked (non-UIA surface): app={displayName}, pt=({clickX},{clickY}), elapsedMs={elapsed.ElapsedMilliseconds}",
                "AppComposerFocus");
            return AppFocusResult.ComposerFocused;
        }

        AppLogger.Info(
            $"Custom integration coordinate fallback unconfirmed: app={displayName}, pt=({clickX},{clickY}), elapsedMs={elapsed.ElapsedMilliseconds}",
            "AppComposerFocus");
        return AppFocusResult.ComposerUnavailable;
    }

    private static IUIAutomationCacheRequest CreateCustomCandidateCacheRequest(IUIAutomation uia)
    {
        var cache = CreateCandidateCacheRequest(uia);
        cache.AddProperty(UiaIds.PropertyLocalizedControlType);
        cache.AddProperty(UiaIds.PropertyClassName);
        cache.AddProperty(UiaIds.PropertyHelpText);
        cache.AddProperty(UiaIds.PropertyAriaRole);
        return cache;
    }

    private static IUIAutomationCondition BuildCustomTargetCondition(IUIAutomation uia, int controlType)
    {
        var typeCond = uia.CreatePropertyCondition(UiaIds.PropertyControlType, controlType);
        var enabledCond = uia.CreatePropertyCondition(UiaIds.PropertyIsEnabled, true);
        var onscreenCond = uia.CreatePropertyCondition(UiaIds.PropertyIsOffscreen, false);
        if (controlType is UiaIds.ControlTypeCustom or UiaIds.ControlTypeDocument)
        {
            var focusableCond = uia.CreatePropertyCondition(UiaIds.PropertyIsKeyboardFocusable, true);
            return uia.CreateAndConditionFromArray([typeCond, enabledCond, onscreenCond, focusableCond]);
        }
        return uia.CreateAndConditionFromArray([typeCond, enabledCond, onscreenCond]);
    }

    internal static IReadOnlyList<int> BuildCandidateScanIndices(int total, int maxCandidates)
    {
        if (total <= 0 || maxCandidates <= 0)
            return [];

        if (total <= maxCandidates)
        {
            var all = new int[total];
            for (int i = 0; i < total; i++)
                all[i] = i;
            return all;
        }

        int headCount = Math.Min(LeadingCustomCandidatesWhenTruncated, maxCandidates);
        int tailCount = maxCandidates - headCount;
        int tailStart = Math.Max(headCount, total - tailCount);
        var indices = new List<int>(headCount + (total - tailStart));
        for (int i = 0; i < headCount; i++)
            indices.Add(i);
        for (int i = tailStart; i < total; i++)
            indices.Add(i);
        return indices;
    }

    private static bool IsReadOnlyCached(IUIAutomationElement element)
    {
        try
        {
            if (element.GetCachedPattern(UiaIds.PatternValue) is IUIAutomationValuePattern value)
                return value.CachedIsReadOnly != 0;
        }
        catch (COMException)
        {
            // Ignore providers without ValuePattern.
        }
        return false;
    }

    private static bool HasCustomAriaEditableFocus(IUIAutomation uia)
    {
        try
        {
            var focused = uia.GetFocusedElement();
            if (focused == null || focused.CurrentIsEnabled == 0 || focused.CurrentIsPassword != 0)
                return false;

            int controlType = focused.CurrentControlType;
            if (controlType == UiaIds.ControlTypeComboBox)
            {
                if (focused.GetCurrentPattern(UiaIds.PatternValue) is IUIAutomationValuePattern value &&
                    value.CurrentIsReadOnly != 0)
                {
                    return false;
                }
                return true;
            }

            if (controlType is UiaIds.ControlTypeCustom or UiaIds.ControlTypeDocument)
            {
                if (focused.CurrentIsKeyboardFocusable == 0)
                    return false;

                string? ariaRole = focused.CurrentAriaRole?.Trim();
                return !string.IsNullOrEmpty(ariaRole) &&
                       (string.Equals(ariaRole, "textbox", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(ariaRole, "searchbox", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(ariaRole, "combobox", StringComparison.OrdinalIgnoreCase));
            }
        }
        catch (COMException)
        {
            // Ignore transient UIA failures during focus verification.
        }
        return false;
    }

    internal static (List<int> AncestorControlTypes, string? Context) ReadCustomAncestorContext(
        IUIAutomationTreeWalker walker,
        IUIAutomationElement element,
        int maxDepth)
    {
        var ancestors = new List<int>(maxDepth);
        var contextBuilder = new StringBuilder();
        var current = element;

        for (int depth = 0; depth < maxDepth; depth++)
        {
            IUIAutomationElement? parent;
            try
            {
                parent = walker.GetParentElement(current);
            }
            catch (COMException)
            {
                break;
            }

            if (parent == null)
                break;

            int parentType;
            try
            {
                parentType = parent.CurrentControlType;
            }
            catch (COMException)
            {
                break;
            }

            ancestors.Add(parentType);
            if (parentType == UiaIds.ControlTypeWindow)
                break;

            try
            {
                string? name = parent.CurrentName;
                if (!string.IsNullOrWhiteSpace(name))
                {
                    if (contextBuilder.Length > 0) contextBuilder.Append(' ');
                    contextBuilder.Append(name.Trim());
                }
            }
            catch (COMException) { }

            current = parent;
        }

        string? context = contextBuilder.Length > 0 ? contextBuilder.ToString() : null;
        return (ancestors, context);
    }
}
