// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using RemoteBuddy.App.Resources;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;

namespace RemoteBuddy.App.Views;

public partial class CommonPhraseOverlayWindow : Window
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

    private readonly Action<RemoteButton> _onInsert;
    private readonly Action _onCloseRequested;
    private nint _targetWindowHandle;
    private IntPtr _winEventHook;
    private WinEventDelegate? _winEventDelegate;

    public CommonPhraseOverlayWindow(
        RemoteModelType? model,
        CommonPhraseStore store,
        nint targetWindowHandle,
        Action<RemoteButton> onInsert,
        Action onCloseRequested)
    {
        _onInsert = onInsert;
        _onCloseRequested = onCloseRequested;
        InitializeComponent();
        BindContent(model, store, targetWindowHandle);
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
        base.OnClosed(e);
    }

    public void BindContent(RemoteModelType? model, CommonPhraseStore store, nint targetWindowHandle)
    {
        _targetWindowHandle = targetWindowHandle;
        EnsureForegroundHook();

        DpadBorder.Visibility = CommonPhraseStore.SupportsBaseButtons(model)
            ? Visibility.Visible
            : Visibility.Collapsed;

        BtnUp.Tag = RemoteButton.Up;
        BtnDown.Tag = RemoteButton.Down;
        BtnLeft.Tag = RemoteButton.Left;
        BtnRight.Tag = RemoteButton.Right;
        BtnOk.Tag = RemoteButton.Ok;

        var directionBrush = UiTheme.Brush("#A6ADB9");
        IconUp.Content = RemoteButtonIcons.Create(model, RemoteButton.Up, 17, directionBrush);
        IconDown.Content = RemoteButtonIcons.Create(model, RemoteButton.Down, 17, directionBrush);
        IconLeft.Content = RemoteButtonIcons.Create(model, RemoteButton.Left, 17, directionBrush);
        IconRight.Content = RemoteButtonIcons.Create(model, RemoteButton.Right, 17, directionBrush);
        IconOk.Content = RemoteButtonIcons.Create(model, RemoteButton.Ok, 22, Brushes.White);

        string unassigned = AppLocalization.Get("CommonPhrases_Unassigned");
        LabelUp.Text = SetButtonAutomationName(BtnUp, RemoteButton.Up, store, unassigned);
        LabelDown.Text = SetButtonAutomationName(BtnDown, RemoteButton.Down, store, unassigned);
        LabelLeft.Text = SetButtonAutomationName(BtnLeft, RemoteButton.Left, store, unassigned);
        LabelRight.Text = SetButtonAutomationName(BtnRight, RemoteButton.Right, store, unassigned);
        LabelOk.Text = SetButtonAutomationName(BtnOk, RemoteButton.Ok, store, unassigned);

        ExtraRowsPanel.Children.Clear();
        if (model == RemoteModelType.G10SProBT)
        {
            BuildG10SExtraLayout(model, store, unassigned);
            return;
        }

        foreach (var row in CommonPhraseStore.GetExtraButtonRows(model))
        {
            var grid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            for (int col = 0; col < 2 && col < row.Length; col++)
            {
                if (row[col] is not { } btn) continue;
                var button = CreateCircleExtraButton(model, btn, store, unassigned);
                Grid.SetColumn(button, col == 0 ? 0 : 2);
                grid.Children.Add(button);
            }

            ExtraRowsPanel.Children.Add(grid);
        }
    }

    private void BuildG10SExtraLayout(RemoteModelType? model, CommonPhraseStore store, string unassigned)
    {
        var secondaryBrush = UiTheme.Brush("#A6ADB9");
        var capsuleBackground = UiTheme.Brush("#FF24272D");
        var borderBrush = UiTheme.Brush("#38FFFFFF");

        // Row 0: Menu in the right column (same 2-column alignment as every other row).
        // Left side is intentionally empty because Home/Back shares one key whose short press cancels.
        var topRow = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var menuButton = CreateCircleExtraButton(model, RemoteButton.Menu, store, unassigned);
        Grid.SetColumn(menuButton, 2);
        topRow.Children.Add(menuButton);
        ExtraRowsPanel.Children.Add(topRow);

        // Middle block: uniform 2-column circular keycaps with a delicate PAGE / Mic / VOL band.
        var middleGrid = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        middleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        middleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        middleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        middleGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        middleGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        middleGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var pageUpButton = CreateCircleExtraButton(
            model, RemoteButton.PageUp, store, unassigned,
            RemoteButtonIcons.CreateShape("up", 16, Brushes.White));
        Grid.SetRow(pageUpButton, 0);
        Grid.SetColumn(pageUpButton, 0);
        middleGrid.Children.Add(pageUpButton);

        var volUpButton = CreateCircleExtraButton(
            model, RemoteButton.VolumeUp, store, unassigned,
            RemoteButtonIcons.CreateShape("plus", 16, Brushes.White));
        Grid.SetRow(volUpButton, 0);
        Grid.SetColumn(volUpButton, 2);
        middleGrid.Children.Add(volUpButton);

        var pageLabel = new TextBlock
        {
            Text = "PAGE",
            FontSize = 9.5,
            FontWeight = FontWeights.Medium,
            Foreground = secondaryBrush,
            Opacity = 0.58,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        Grid.SetRow(pageLabel, 1);
        Grid.SetColumn(pageLabel, 0);
        middleGrid.Children.Add(pageLabel);

        var micLandmark = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(17),
            Background = capsuleBackground,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            Opacity = 0.62,
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 2),
            Child = RemoteButtonIcons.Create(model, RemoteButton.Voice, 15, secondaryBrush)
        };
        Grid.SetRow(micLandmark, 1);
        Grid.SetColumn(micLandmark, 0);
        Grid.SetColumnSpan(micLandmark, 3);
        middleGrid.Children.Add(micLandmark);

        var volLabel = new TextBlock
        {
            Text = "VOL",
            FontSize = 9.5,
            FontWeight = FontWeights.Medium,
            Foreground = secondaryBrush,
            Opacity = 0.58,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        Grid.SetRow(volLabel, 1);
        Grid.SetColumn(volLabel, 2);
        middleGrid.Children.Add(volLabel);

        var pageDownButton = CreateCircleExtraButton(
            model, RemoteButton.PageDown, store, unassigned,
            RemoteButtonIcons.CreateShape("down", 16, Brushes.White));
        Grid.SetRow(pageDownButton, 2);
        Grid.SetColumn(pageDownButton, 0);
        middleGrid.Children.Add(pageDownButton);

        var volDownButton = CreateCircleExtraButton(
            model, RemoteButton.VolumeDown, store, unassigned,
            RemoteButtonIcons.CreateShape("minus", 16, Brushes.White));
        Grid.SetRow(volDownButton, 2);
        Grid.SetColumn(volDownButton, 2);
        middleGrid.Children.Add(volDownButton);

        ExtraRowsPanel.Children.Add(middleGrid);

        // Bottom row: DEL and Mute aligned to the same spacious 2-column grid (no horizontal pinching).
        var bottomRow = new Grid { Margin = new Thickness(0, 6, 0, 3) };
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        bottomRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var deleteButton = CreateCircleExtraButton(model, RemoteButton.Delete, store, unassigned);
        Grid.SetColumn(deleteButton, 0);
        bottomRow.Children.Add(deleteButton);
        var muteButton = CreateCircleExtraButton(model, RemoteButton.Mute, store, unassigned);
        Grid.SetColumn(muteButton, 2);
        bottomRow.Children.Add(muteButton);
        ExtraRowsPanel.Children.Add(bottomRow);
    }

    private Button CreateCircleExtraButton(
        RemoteModelType? model,
        RemoteButton btn,
        CommonPhraseStore store,
        string unassigned,
        FrameworkElement? iconOverride = null)
    {
        var button = new Button
        {
            Tag = btn,
            Padding = new Thickness(3),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };
        button.Click += OnButtonClick;

        var cap = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(19),
            Background = UiTheme.Brush("#FF2E323B"),
            BorderBrush = UiTheme.Brush("#38FFFFFF"),
            BorderThickness = new Thickness(1),
            Child = iconOverride ?? RemoteButtonIcons.Create(model, btn, 20, Brushes.White)
        };

        string label = SetButtonAutomationName(button, btn, store, unassigned);
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(cap);
        stack.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11.5,
            Foreground = UiTheme.Brush("#D9FFFFFF"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 120,
            Margin = new Thickness(0, 4, 0, 0)
        });
        button.Content = stack;
        return button;
    }

    private static string SetButtonAutomationName(
        Button button,
        RemoteButton remoteButton,
        CommonPhraseStore store,
        string unassigned)
    {
        string label = store.GetPhrase(remoteButton)?.Label ?? unassigned;
        AutomationProperties.SetName(button, $"{RemoteButtonMetadata.GetDisplayName(remoteButton)}: {label}");
        return label;
    }

    private void OnButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RemoteButton btn })
        {
            _onInsert(btn);
        }
    }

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
            Dispatcher.BeginInvoke(() => _onCloseRequested());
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
