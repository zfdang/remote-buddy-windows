// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.Views;

internal sealed record TrayVoiceModeMenuItem(int Index, string DisplayName, bool IsActive, bool IsEnabled);

internal sealed record TrayVoiceModeMenuState(
    IReadOnlyList<TrayVoiceModeMenuItem> Items,
    string EmptyLabel)
{
    public bool IsEmpty => Items.Count == 0;
}

internal static class TrayVoiceModeMenuBuilder
{
    public static TrayVoiceModeMenuState Build(VoiceInputModes? modes, bool isEnabled)
    {
        string emptyLabel = AppLocalization.Get("Tray_Menu_VoiceInputMode_None");
        if (modes == null || modes.Entries.Count == 0)
        {
            return new TrayVoiceModeMenuState([], emptyLabel);
        }

        var items = new List<TrayVoiceModeMenuItem>(modes.Entries.Count);
        for (int i = 0; i < modes.Entries.Count; i++)
        {
            items.Add(new TrayVoiceModeMenuItem(
                i,
                modes.Entries[i].DisplayName,
                IsActive: i == modes.ActiveIndex,
                IsEnabled: isEnabled));
        }
        return new TrayVoiceModeMenuState(items, emptyLabel);
    }
}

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
    internal const int CommandSelectVoiceModeBase = 100;

    private readonly Action<int> _onCommandSelected;
    private readonly List<Button> _voiceModeSubmenuButtons = [];
    private bool _commandDispatched;
    private bool _isClosing;

    internal int SelectedCommand { get; private set; }
    internal IReadOnlyList<Button> VoiceModeSubmenuButtonsForTest => _voiceModeSubmenuButtons;
    internal bool IsVoiceModeSubmenuOpenForTest => VoiceModeSubmenuPopup.IsOpen;

    internal static bool TryGetVoiceModeIndex(int command, out int index)
    {
        if (command >= CommandSelectVoiceModeBase)
        {
            index = command - CommandSelectVoiceModeBase;
            return true;
        }
        index = -1;
        return false;
    }

    public TrayContextMenuWindow(Action<int> onCommandSelected)
        : this(onCommandSelected, null)
    {
    }

    internal TrayContextMenuWindow(Action<int> onCommandSelected, TrayVoiceModeMenuState? voiceModeMenu)
    {
        _onCommandSelected = onCommandSelected ?? throw new ArgumentNullException(nameof(onCommandSelected));
        InitializeComponent();
        ShowMenuButton.Content = AppLocalization.Get("Tray_Menu_Show");
        VoiceModeMenuLabel.Text = AppLocalization.Get("Tray_Menu_VoiceInputMode");
        ResetVoiceMenuButton.Content = AppLocalization.Get("Tray_Menu_ResetVoiceState");
        ExitMenuButton.Content = AppLocalization.Get("Tray_Menu_Exit");
        PopulateVoiceModeSubmenu(voiceModeMenu ?? TrayVoiceModeMenuBuilder.Build(null, isEnabled: false));
    }

    private void PopulateVoiceModeSubmenu(TrayVoiceModeMenuState state)
    {
        VoiceModeSubmenuPanel.Children.Clear();
        _voiceModeSubmenuButtons.Clear();

        var itemStyle = (Style)Resources["TrayMenuItemButtonStyle"];
        if (state.IsEmpty)
        {
            var emptyButton = new Button
            {
                Style = itemStyle,
                Content = state.EmptyLabel,
                IsEnabled = false
            };
            VoiceModeSubmenuPanel.Children.Add(emptyButton);
            _voiceModeSubmenuButtons.Add(emptyButton);
            return;
        }

        foreach (var item in state.Items)
        {
            var contentGrid = new Grid();
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            contentGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var checkMark = new TextBlock
            {
                Text = item.IsActive ? "✓" : string.Empty,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(checkMark, 0);
            contentGrid.Children.Add(checkMark);

            var label = new TextBlock
            {
                Text = item.DisplayName,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = 240,
                ToolTip = item.DisplayName,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(label, 1);
            contentGrid.Children.Add(label);

            var button = new Button
            {
                Style = itemStyle,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = contentGrid,
                IsEnabled = item.IsEnabled,
                Tag = item.Index
            };
            button.Click += OnVoiceModeItemClicked;
            VoiceModeSubmenuPanel.Children.Add(button);
            _voiceModeSubmenuButtons.Add(button);
        }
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
        VoiceModeSubmenuPopup.IsOpen = false;
        base.OnClosed(e);
    }

    internal void OpenVoiceModeSubmenuForTest() => VoiceModeSubmenuPopup.IsOpen = true;
    internal void SelectVoiceModeForTest(int index) => SelectCommand(CommandSelectVoiceModeBase + index);
    internal void SelectCommandForTest(int command) => SelectCommand(command);

    private void OnShowClicked(object sender, RoutedEventArgs e) => SelectCommand(CommandShow);
    private void OnVoiceModeMenuClicked(object sender, RoutedEventArgs e) => VoiceModeSubmenuPopup.IsOpen = true;
    private void OnVoiceModeMenuMouseEnter(object sender, MouseEventArgs e) => VoiceModeSubmenuPopup.IsOpen = true;
    private void OnNonSubmenuItemMouseEnter(object sender, MouseEventArgs e) => VoiceModeSubmenuPopup.IsOpen = false;
    private void OnResetVoiceClicked(object sender, RoutedEventArgs e) => SelectCommand(CommandResetVoice);
    private void OnExitClicked(object sender, RoutedEventArgs e) => SelectCommand(CommandExit);

    private void OnVoiceModeItemClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int index })
        {
            SelectCommand(CommandSelectVoiceModeBase + index);
        }
    }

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
        VoiceModeSubmenuPopup.IsOpen = false;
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
