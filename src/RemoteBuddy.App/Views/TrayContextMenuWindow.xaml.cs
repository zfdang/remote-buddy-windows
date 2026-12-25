// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.App.Views;

/// <summary>
/// Non-modal WPF popup menu for the system tray icon. Replaces Win32 TrackPopupMenuEx
/// because its modal message loop can deadlock on hidden RawInput HWNDs when
/// WM_INPUT_DEVICE_CHANGE bursts arrive while the menu is open.
/// </summary>
public partial class TrayContextMenuWindow : Window
{
    internal const int CommandShow = 1;
    internal const int CommandResetVoice = 2;
    internal const int CommandExit = 3;

    private readonly Action<int> _onCommandSelected;
    private bool _commandDispatched;
    private bool _isClosing;

    internal int SelectedCommand { get; private set; }

    public TrayContextMenuWindow(Action<int> onCommandSelected)
    {
        _onCommandSelected = onCommandSelected ?? throw new ArgumentNullException(nameof(onCommandSelected));
        InitializeComponent();
        ShowMenuButton.Content = AppLocalization.Get("Tray_Menu_Show");
        ResetVoiceMenuButton.Content = AppLocalization.Get("Tray_Menu_ResetVoiceState");
        ExitMenuButton.Content = AppLocalization.Get("Tray_Menu_Exit");
    }

    public void ShowAtCursor(int cursorX, int cursorY)
    {
        Opacity = 0;
        if (!IsVisible) Show();
        UpdateLayout();
        PositionNearCursor(cursorX, cursorY);
        Opacity = 1;
        Activate();
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0)
        {
            SetForegroundWindow(hwnd);
        }
        Focus();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0) return;

        const int extendedStyle = -20;
        const int toolWindow = 0x00000080;
        int style = GetWindowLongW(hwnd, extendedStyle) | toolWindow;
        SetWindowLongW(hwnd, extendedStyle, style);
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);
        CloseSafely();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseSafely();
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _isClosing = true;
        base.OnClosed(e);
    }

    internal void SelectCommandForTest(int command) => SelectCommand(command);

    private void OnShowClicked(object sender, RoutedEventArgs e) => SelectCommand(CommandShow);
    private void OnResetVoiceClicked(object sender, RoutedEventArgs e) => SelectCommand(CommandResetVoice);
    private void OnExitClicked(object sender, RoutedEventArgs e) => SelectCommand(CommandExit);

    private void SelectCommand(int command)
    {
        if (_commandDispatched) return;
        _commandDispatched = true;
        SelectedCommand = command;
        CloseSafely();
        _onCommandSelected(command);
    }

    private void CloseSafely()
    {
        if (_isClosing) return;
        _isClosing = true;
        try { Close(); } catch { }
    }

    private void PositionNearCursor(int cursorX, int cursorY)
    {
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == 0 || !GetWindowRect(hwnd, out var bounds)) return;

        int width = Math.Max(1, bounds.Right - bounds.Left);
        int height = Math.Max(1, bounds.Bottom - bounds.Top);

        const uint monitorDefaultToNearest = 2;
        nint monitor = MonitorFromPoint(new NativePoint { X = cursorX, Y = cursorY }, monitorDefaultToNearest);
        var info = new MonitorInformation { Size = Marshal.SizeOf<MonitorInformation>() };
        int x = cursorX;
        int y = cursorY - height;

        if (GetMonitorInfoW(monitor, ref info))
        {
            // Keep menu inside MonitorArea (taskbar tray clicks live outside WorkArea).
            var area = info.MonitorArea;
            if (y < area.Top) y = cursorY;
            if (y + height > area.Bottom) y = Math.Max(area.Top, area.Bottom - height);
            if (x + width > area.Right) x = Math.Max(area.Left, cursorX - width);
            if (x < area.Left) x = area.Left;
        }

        const nint hwndTopmost = -1;
        const uint swpNoSizeNoActivate = 0x0001 | 0x0010;
        SetWindowPos(hwnd, hwndTopmost, x, y, 0, 0, swpNoSizeNoActivate);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInformation
    {
        public int Size;
        public NativeRect MonitorArea, WorkArea;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowLongW(nint window, int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int SetWindowLongW(nint window, int index, int value);

    [DllImport("user32.dll")]
    private static extern nint MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInformation information);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetWindowRect(nint window, out NativeRect rectangle);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
}
