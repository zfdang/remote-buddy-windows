// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using RemoteBuddy.App.Views;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Integrations;

namespace RemoteBuddy.App.Services;

public enum CustomIntegrationCaptureStatus
{
    SuccessUiAutomation,
    SuccessWindowCoordinate,
    SensitiveFieldBlocked,
    LaunchFailed,
    Cancelled,
    TimedOut
}

public sealed record CustomIntegrationCaptureResult(
    CustomIntegrationCaptureStatus Status,
    CustomIntegrationInputTarget? Target = null);

public interface ICustomIntegrationCaptureService
{
    Task<CustomIntegrationCaptureResult> CaptureAsync(
        AppIntegrationEntry entry,
        CancellationToken cancellationToken);
}

internal sealed class CustomIntegrationCaptureService : ICustomIntegrationCaptureService
{
    private static readonly TimeSpan CaptureTimeout = TimeSpan.FromSeconds(45);

    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const int WmKeyDown = 0x0100;
    private const int WmLButtonDown = 0x0201;
    private const int VkEscape = 0x1B;
    private const uint GaRoot = 2;

    private delegate nint HookProc(int nCode, nint wParam, nint lParam);

    public async Task<CustomIntegrationCaptureResult> CaptureAsync(
        AppIntegrationEntry entry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);

        AppLogger.Info(
            $"Custom integration capture start: app={entry.DisplayName}, id={entry.Id}",
            "CustomIntegrationCapture");

        if (!WindowsApplicationLauncher.LaunchOrActivateIntegrationEntry(entry, strictRecordedTarget: false, showFailure: _ => { }))
        {
            AppLogger.Info(
                $"Custom integration capture launch failed: app={entry.DisplayName}",
                "CustomIntegrationCapture");
            return new CustomIntegrationCaptureResult(CustomIntegrationCaptureStatus.LaunchFailed);
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null)
        {
            return new CustomIntegrationCaptureResult(CustomIntegrationCaptureStatus.Cancelled);
        }

        var tcs = new TaskCompletionSource<CustomIntegrationCaptureResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        CustomIntegrationCaptureOverlayWindow? overlay = null;
        nint mouseHook = 0;
        nint keyboardHook = 0;
        HookProc? mouseProc = null;
        HookProc? keyboardProc = null;
        int inspecting = 0;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(CaptureTimeout);

        using var cancelReg = timeoutCts.Token.Register(() =>
        {
            var status = cancellationToken.IsCancellationRequested
                ? CustomIntegrationCaptureStatus.Cancelled
                : CustomIntegrationCaptureStatus.TimedOut;
            tcs.TrySetResult(new CustomIntegrationCaptureResult(status));
        });

        try
        {
            await dispatcher.InvokeAsync(() =>
            {
                overlay = new CustomIntegrationCaptureOverlayWindow(entry.DisplayName);
                overlay.CancelRequested += () =>
                    tcs.TrySetResult(new CustomIntegrationCaptureResult(CustomIntegrationCaptureStatus.Cancelled));
                overlay.Show();

                mouseProc = (nCode, wParam, lParam) =>
                {
                    if (nCode >= 0 && wParam == WmLButtonDown && !tcs.Task.IsCompleted)
                    {
                        var hookStruct = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                        int clickX = hookStruct.pt.X;
                        int clickY = hookStruct.pt.Y;
                        if (Interlocked.CompareExchange(ref inspecting, 1, 0) == 0)
                        {
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    if (!TryMatchTargetWindowAtPoint(clickX, clickY, entry, out nint topWindow, out uint pid, out string? matchedProcessName))
                                    {
                                        Volatile.Write(ref inspecting, 0);
                                        return;
                                    }

                                    // Allow target application to receive the click and update focus.
                                    await Task.Delay(90, timeoutCts.Token).ConfigureAwait(false);
                                    if (tcs.Task.IsCompleted)
                                        return;

                                    var result = InspectClickedInput(clickX, clickY, topWindow, pid, entry, matchedProcessName);
                                    tcs.TrySetResult(result);
                                }
                                catch (OperationCanceledException)
                                {
                                    // Cancellation or timeout already completed tcs.
                                }
                                catch (Exception ex)
                                {
                                    AppLogger.Warn($"Custom integration capture inspect failed: {ex.Message}", "CustomIntegrationCapture");
                                    tcs.TrySetResult(new CustomIntegrationCaptureResult(CustomIntegrationCaptureStatus.Cancelled));
                                }
                            });
                        }
                    }
                    return CallNextHookEx(mouseHook, nCode, wParam, lParam);
                };

                keyboardProc = (nCode, wParam, lParam) =>
                {
                    if (nCode >= 0 && wParam == WmKeyDown && !tcs.Task.IsCompleted)
                    {
                        var hookStruct = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                        if (hookStruct.vkCode == VkEscape)
                        {
                            tcs.TrySetResult(new CustomIntegrationCaptureResult(CustomIntegrationCaptureStatus.Cancelled));
                        }
                    }
                    return CallNextHookEx(keyboardHook, nCode, wParam, lParam);
                };

                nint moduleHandle = GetModuleHandle(null);
                mouseHook = SetWindowsHookEx(WhMouseLl, mouseProc, moduleHandle, 0);
                int mouseHookErr = mouseHook == 0 ? Marshal.GetLastWin32Error() : 0;
                keyboardHook = SetWindowsHookEx(WhKeyboardLl, keyboardProc, moduleHandle, 0);
                int keyboardHookErr = keyboardHook == 0 ? Marshal.GetLastWin32Error() : 0;
                if (mouseHook == 0)
                {
                    AppLogger.Warn($"Failed to install WH_MOUSE_LL hook: err={mouseHookErr}", "CustomIntegrationCapture");
                    tcs.TrySetResult(new CustomIntegrationCaptureResult(CustomIntegrationCaptureStatus.Cancelled));
                }
                else if (keyboardHook == 0)
                {
                    AppLogger.Warn($"Failed to install WH_KEYBOARD_LL hook (Esc cancel unavailable): err={keyboardHookErr}", "CustomIntegrationCapture");
                }
            });

            var finalResult = await tcs.Task.ConfigureAwait(false);
            AppLogger.Info(
                $"Custom integration capture finished: app={entry.DisplayName}, status={finalResult.Status}, kind={finalResult.Target?.Kind}",
                "CustomIntegrationCapture");
            return finalResult;
        }
        finally
        {
            if (!dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
            {
                try
                {
                    await dispatcher.InvokeAsync(CleanupCaptureUiAndHooks);
                }
                catch (TaskCanceledException)
                {
                    CleanupHooksDirectly();
                }
            }
            else
            {
                CleanupHooksDirectly();
            }
            GC.KeepAlive(mouseProc);
            GC.KeepAlive(keyboardProc);
        }

        void CleanupCaptureUiAndHooks()
        {
            CleanupHooksDirectly();
            if (overlay != null)
            {
                try { overlay.Close(); } catch { }
                overlay = null;
            }
        }

        void CleanupHooksDirectly()
        {
            if (mouseHook != 0)
            {
                UnhookWindowsHookEx(mouseHook);
                mouseHook = 0;
            }
            if (keyboardHook != 0)
            {
                UnhookWindowsHookEx(keyboardHook);
                keyboardHook = 0;
            }
        }
    }

    private static bool TryMatchTargetWindowAtPoint(
        int x,
        int y,
        AppIntegrationEntry entry,
        out nint topWindow,
        out uint processId,
        out string? matchedProcessName)
    {
        topWindow = 0;
        processId = 0;
        matchedProcessName = null;

        nint hwnd = WindowFromPoint(new POINT { X = x, Y = y });
        if (hwnd == 0) return false;

        nint root = GetAncestor(hwnd, GaRoot);
        if (root == 0) root = hwnd;

        if (GetWindowThreadProcessId(root, out uint pid) == 0 || pid == (uint)Environment.ProcessId)
            return false;

        string? exePath = ForegroundApplication.ReadExecutablePath(pid);
        string? pfn = ForegroundApplication.TryReadPackageFamilyName(pid);
        string? procName = null;
        try
        {
            using var proc = Process.GetProcessById((int)pid);
            procName = proc.ProcessName;
        }
        catch { }

        if (!entry.MatchesApplication(procName, exePath, pfn))
            return false;

        string normalized = CustomApplicationIntegrationPolicy.NormalizeProcessName(procName);
        if (string.IsNullOrEmpty(normalized) && !string.IsNullOrWhiteSpace(exePath))
            normalized = CustomApplicationIntegrationPolicy.NormalizeProcessName(System.IO.Path.GetFileNameWithoutExtension(exePath));

        topWindow = root;
        processId = pid;
        matchedProcessName = string.IsNullOrEmpty(normalized) ? null : normalized;
        return true;
    }

    private static CustomIntegrationCaptureResult InspectClickedInput(
        int clickX,
        int clickY,
        nint topWindow,
        uint processId,
        AppIntegrationEntry entry,
        string? targetProcessName)
    {
        if (!GetWindowRect(topWindow, out var winRect))
            return new CustomIntegrationCaptureResult(CustomIntegrationCaptureStatus.Cancelled);

        var coordTarget = CustomIntegrationCoordinateTarget.FromClick(
            clickX, clickY,
            winRect.Left, winRect.Top, winRect.Right, winRect.Bottom);

        try
        {
            var uia = NativeUiAutomation.Create(connectionTimeoutMs: 400, transactionTimeoutMs: 800);
            var walker = uia.ControlViewWalker;

            IUIAutomationElement? element = TryFindCapturedElement(uia, walker, clickX, clickY, processId);
            if (element != null)
            {
                bool isPassword = false;
                try { isPassword = element.CurrentIsPassword != 0; } catch (COMException) { }

                int controlType = 0;
                string? localizedControlType = null;
                string? automationId = null;
                string? name = null;
                string? helpText = null;
                string? className = null;
                string? ariaRole = null;
                NativeRect bounds = default;

                try { controlType = element.CurrentControlType; } catch (COMException) { }
                try { localizedControlType = NullIfBlank(element.CurrentLocalizedControlType); } catch (COMException) { }
                try { automationId = NullIfBlank(element.CurrentAutomationId); } catch (COMException) { }
                try { name = NullIfBlank(element.CurrentName); } catch (COMException) { }
                try { helpText = NullIfBlank(element.CurrentHelpText); } catch (COMException) { }
                try { className = NullIfBlank(element.CurrentClassName); } catch (COMException) { }
                try { ariaRole = NullIfBlank(element.CurrentAriaRole); } catch (COMException) { }
                try { bounds = element.CurrentBoundingRectangle; } catch (COMException) { }

                var (ancestors, context) = AppComposerFocus.ReadCustomAncestorContext(walker, element, 6);

                if (isPassword || CustomIntegrationUiaMatcher.ContainsSensitiveTerms(automationId, name, helpText, ariaRole, context))
                {
                    AppLogger.Info(
                        $"Custom integration capture blocked sensitive field: app={entry.DisplayName}, isPassword={isPassword}, controlType={controlType}",
                        "CustomIntegrationCapture");
                    return new CustomIntegrationCaptureResult(CustomIntegrationCaptureStatus.SensitiveFieldBlocked);
                }

                if (IsCapturedElementEditable(element, controlType))
                {
                    var frame = NormalizedAccessibilityFrame.TryFromBounds(
                        bounds.Left, bounds.Top, bounds.Right, bounds.Bottom,
                        winRect.Left, winRect.Top, winRect.Right, winRect.Bottom);

                    var uiaTarget = new CustomIntegrationUiaTarget
                    {
                        ControlType = controlType,
                        LocalizedControlType = localizedControlType,
                        AutomationId = automationId,
                        Name = name,
                        HelpText = helpText,
                        ClassName = className,
                        AriaRole = ariaRole,
                        Context = context,
                        AncestorControlTypes = ancestors,
                        NormalizedFrame = frame
                    };

                    var target = new CustomIntegrationInputTarget
                    {
                        Kind = CustomIntegrationTargetKind.UiAutomation,
                        TargetProcessName = targetProcessName,
                        UiAutomation = uiaTarget,
                        Coordinate = coordTarget,
                        CapturedAtUtc = DateTimeOffset.UtcNow
                    };
                    return new CustomIntegrationCaptureResult(CustomIntegrationCaptureStatus.SuccessUiAutomation, target);
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
        {
            AppLogger.Info(
                $"Custom integration UIA capture unavailable, using coordinate target: app={entry.DisplayName}, err={ex.Message}",
                "CustomIntegrationCapture");
        }

        if (coordTarget != null)
        {
            var target = new CustomIntegrationInputTarget
            {
                Kind = CustomIntegrationTargetKind.WindowCoordinate,
                TargetProcessName = targetProcessName,
                Coordinate = coordTarget,
                CapturedAtUtc = DateTimeOffset.UtcNow
            };
            return new CustomIntegrationCaptureResult(CustomIntegrationCaptureStatus.SuccessWindowCoordinate, target);
        }

        return new CustomIntegrationCaptureResult(CustomIntegrationCaptureStatus.Cancelled);
    }

    internal static bool ContainsPointWithMargin(
        int left, int top, int right, int bottom,
        int x, int y,
        int marginPx = 12)
    {
        if (right <= left || bottom <= top)
            return false;

        return x >= left - marginPx &&
               x <= right + marginPx &&
               y >= top - marginPx &&
               y <= bottom + marginPx;
    }

    private static IUIAutomationElement? TryFindCapturedElement(
        IUIAutomation uia,
        IUIAutomationTreeWalker walker,
        int clickX,
        int clickY,
        uint processId)
    {
        // Prefer the element that actually received keyboard focus from the click if it is in the target process
        // and its bounds contain the clicked point (so stale focus elsewhere never overrides what the user clicked).
        try
        {
            var focused = uia.GetFocusedElement();
            if (focused != null && (uint)focused.CurrentProcessId == processId)
            {
                var bounds = focused.CurrentBoundingRectangle;
                int type = focused.CurrentControlType;
                if (ContainsPointWithMargin(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom, clickX, clickY) &&
                    IsCapturedElementEditable(focused, type))
                {
                    return focused;
                }
            }
        }
        catch (COMException) { }

        // Fall back to hit-testing the clicked point and walking up to an editable ancestor if needed.
        try
        {
            var hit = uia.ElementFromPoint(new NativePoint { X = clickX, Y = clickY });
            var current = hit;
            for (int depth = 0; current != null && depth < 5; depth++)
            {
                if ((uint)current.CurrentProcessId != processId)
                    break;

                int type = current.CurrentControlType;
                if (IsCapturedElementEditable(current, type))
                    return current;
                if (type == UiaIds.ControlTypeWindow)
                    break;
                current = walker.GetParentElement(current);
            }
            return hit != null && (uint)hit.CurrentProcessId == processId ? hit : null;
        }
        catch (COMException)
        {
            return null;
        }
    }

    private static bool IsCapturedElementEditable(IUIAutomationElement element, int controlType)
    {
        if (!CustomIntegrationUiaMatcher.IsEditableControlType(controlType))
            return false;

        bool hasValuePattern = false;
        bool isReadOnly = false;
        try
        {
            if (element.GetCurrentPattern(UiaIds.PatternValue) is IUIAutomationValuePattern value)
            {
                hasValuePattern = true;
                isReadOnly = value.CurrentIsReadOnly != 0;
            }
        }
        catch (COMException) { }

        if (controlType is CustomIntegrationUiaMatcher.ControlTypeEdit or CustomIntegrationUiaMatcher.ControlTypeComboBox)
            return !hasValuePattern || !isReadOnly;

        // Document and Custom wrappers (e.g., Chromium/Electron panes) must be keyboard-focusable
        // and either expose a writable ValuePattern or declare an input ARIA role.
        bool isKeyboardFocusable = false;
        try { isKeyboardFocusable = element.CurrentIsKeyboardFocusable != 0; } catch (COMException) { }
        if (!isKeyboardFocusable)
            return false;

        if (hasValuePattern)
            return !isReadOnly;

        string? ariaRole = null;
        try { ariaRole = NullIfBlank(element.CurrentAriaRole); } catch (COMException) { }
        return ariaRole != null &&
               (string.Equals(ariaRole, "textbox", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ariaRole, "searchbox", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ariaRole, "combobox", StringComparison.OrdinalIgnoreCase));
    }

    private static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public nint dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int idHook, HookProc lpfn, nint hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hhk);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint gaFlags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hWnd, out RECT lpRect);
}
