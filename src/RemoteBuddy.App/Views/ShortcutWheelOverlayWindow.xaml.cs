// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;

namespace RemoteBuddy.App.Views;

public partial class ShortcutWheelOverlayWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const uint EventSystemForeground = 0x0003;
    private const uint WineventOutOfContext = 0x0000;
    private const uint WineventSkipOwnProcess = 0x0002;

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    private readonly Action<RemoteButton> _onSelect;
    private readonly Action _onCloseRequested;
    private nint _targetWindowHandle;
    private IntPtr _winEventHook;
    private WinEventDelegate? _winEventDelegate;

    public ShortcutWheelOverlayWindow(
        RemoteModelType? model,
        IReadOnlyDictionary<RemoteButton, string> labels,
        nint targetWindowHandle,
        Action<RemoteButton> onSelect,
        Action onCloseRequested)
    {
        _onSelect = onSelect;
        _onCloseRequested = onCloseRequested;
        InitializeComponent();
        WheelControl.ButtonClicked += OnWheelButtonClicked;
        BindContent(model, labels, targetWindowHandle);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            nint style = GetWindowLongPtr(hwnd, GwlExStyle);
            SetWindowLongPtr(hwnd, GwlExStyle, style | WsExNoActivate | WsExToolWindow);
            EnsureForegroundHook();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_winEventHook != IntPtr.Zero)
        {
            UnhookWinEvent(_winEventHook);
            _winEventHook = IntPtr.Zero;
        }
        _winEventDelegate = null;
        WheelControl.ButtonClicked -= OnWheelButtonClicked;
        base.OnClosed(e);
    }

    public void BindContent(RemoteModelType? model, IReadOnlyDictionary<RemoteButton, string> labels, nint targetWindowHandle)
    {
        _targetWindowHandle = targetWindowHandle;
        EnsureForegroundHook();
        WheelControl.Buttons = ShortcutWheel.Buttons(model ?? RemoteModelType.Unknown);
        WheelControl.Labels = labels;
        WheelControl.SelectedButton = null;
    }

    private void OnWheelButtonClicked(RemoteButton button) => _onSelect(button);

    private void OnCloseClick(object sender, RoutedEventArgs e) => _onCloseRequested();

    private void EnsureForegroundHook()
    {
        if (_winEventHook != IntPtr.Zero || _targetWindowHandle == 0) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        _winEventDelegate ??= OnForegroundWindowChanged;
        _winEventHook = SetWinEventHook(
            EventSystemForeground,
            EventSystemForeground,
            IntPtr.Zero,
            _winEventDelegate,
            0,
            0,
            WineventOutOfContext | WineventSkipOwnProcess);
    }

    private void OnForegroundWindowChanged(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (hwnd != IntPtr.Zero && _targetWindowHandle != 0 && hwnd != _targetWindowHandle)
        {
            nint expectedTarget = _targetWindowHandle;
            Dispatcher.BeginInvoke(() =>
            {
                if (_winEventHook != IntPtr.Zero && _targetWindowHandle == expectedTarget)
                {
                    _onCloseRequested();
                }
            });
        }
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(IntPtr hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);
}
