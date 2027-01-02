// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using RemoteBuddy.App.Resources;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;

namespace RemoteBuddy.App.Views.Controls;

/// <summary>
/// Reusable nine-slot shortcut wheel (eight outer sectors clockwise from twelve o'clock
/// plus a configurable center OK circle). Used both by the mapping editor (slot selection)
/// and the runtime overlay.
/// </summary>
public sealed class ShortcutWheelControl : Grid
{
    private const double SectorHalfAngle = 22.5;
    private const double InnerRadiusRatio = 88.0 / 472.0;
    private const double LabelRadiusRatio = 161.0 / 472.0;

    public static readonly DependencyProperty ButtonsProperty = DependencyProperty.Register(
        nameof(Buttons),
        typeof(IReadOnlyList<RemoteButton>),
        typeof(ShortcutWheelControl),
        new PropertyMetadata(null, OnVisualChanged));

    public static readonly DependencyProperty LabelsProperty = DependencyProperty.Register(
        nameof(Labels),
        typeof(IReadOnlyDictionary<RemoteButton, string>),
        typeof(ShortcutWheelControl),
        new PropertyMetadata(null, OnVisualChanged));

    public static readonly DependencyProperty SelectedButtonProperty = DependencyProperty.Register(
        nameof(SelectedButton),
        typeof(RemoteButton?),
        typeof(ShortcutWheelControl),
        new PropertyMetadata(null, OnVisualChanged));

    public static readonly DependencyProperty DiameterProperty = DependencyProperty.Register(
        nameof(Diameter),
        typeof(double),
        typeof(ShortcutWheelControl),
        new PropertyMetadata(316.0, OnVisualChanged));

    public static readonly DependencyProperty ShowHintProperty = DependencyProperty.Register(
        nameof(ShowHint),
        typeof(bool),
        typeof(ShortcutWheelControl),
        new PropertyMetadata(true, OnVisualChanged));

    public event Action<RemoteButton>? ButtonClicked;

    public IReadOnlyList<RemoteButton>? Buttons
    {
        get => (IReadOnlyList<RemoteButton>?)GetValue(ButtonsProperty);
        set => SetValue(ButtonsProperty, value);
    }

    public IReadOnlyDictionary<RemoteButton, string>? Labels
    {
        get => (IReadOnlyDictionary<RemoteButton, string>?)GetValue(LabelsProperty);
        set => SetValue(LabelsProperty, value);
    }

    public RemoteButton? SelectedButton
    {
        get => (RemoteButton?)GetValue(SelectedButtonProperty);
        set => SetValue(SelectedButtonProperty, value);
    }

    public double Diameter
    {
        get => (double)GetValue(DiameterProperty);
        set => SetValue(DiameterProperty, value);
    }

    public bool ShowHint
    {
        get => (bool)GetValue(ShowHintProperty);
        set => SetValue(ShowHintProperty, value);
    }

    public ShortcutWheelControl()
    {
        AutomationProperties.SetName(this, AppLocalization.Get("Wheel_Title"));
        Rebuild();
    }

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ShortcutWheelControl control) control.Rebuild();
    }

    private void Rebuild()
    {
        AutomationProperties.SetName(this, AppLocalization.Get("Wheel_Title"));
        Children.Clear();
        double size = Diameter > 0 ? Diameter : 316.0;
        Width = size;
        Height = size;
        var buttons = Buttons ?? [];

        var canvas = new Canvas { Width = size, Height = size, Background = Brushes.Transparent, ClipToBounds = false };
        Children.Add(canvas);

        double cx = size / 2.0;
        double cy = size / 2.0;
        double outerRadius = size / 2.0 - 1.0;
        double innerRadius = size * InnerRadiusRatio;

        canvas.Children.Add(new Ellipse
        {
            Width = size,
            Height = size,
            Fill = UiTheme.Brush("#F51B1D22"),
            Stroke = UiTheme.Brush("#CC3A5A80"),
            StrokeThickness = 2,
            IsHitTestVisible = false
        });

        var ringButtons = buttons.Where(b => b != RemoteButton.Ok).ToArray();
        bool hasCenterOk = buttons.Contains(RemoteButton.Ok);

        for (int index = 0; index < ringButtons.Length; index++)
        {
            var button = ringButtons[index];
            double degrees = index * 45.0 - 90.0;
            bool selected = SelectedButton == button;
            string label = Labels != null && Labels.TryGetValue(button, out var text) ? text : string.Empty;
            string displayName = RemoteButtonMetadata.GetDisplayName(button);
            string tooltip = string.IsNullOrEmpty(label) ? displayName : $"{displayName} · {label}";

            var sector = new Path
            {
                Data = BuildSectorGeometry(cx, cy, outerRadius, innerRadius, degrees - SectorHalfAngle, degrees + SectorHalfAngle),
                Fill = selected ? UiTheme.Brush("#CC1B3C5E") : Brushes.Transparent,
                Stroke = selected ? UiTheme.Brush("#FF3399FF") : UiTheme.Brush("#24FFFFFF"),
                StrokeThickness = selected ? 1.5 : 1,
                Cursor = Cursors.Hand,
                Tag = button,
                ToolTip = tooltip
            };
            AutomationProperties.SetName(sector, tooltip);
            sector.MouseLeftButtonUp += OnSlotMouseUp;
            Panel.SetZIndex(sector, selected ? 1 : 0);
            canvas.Children.Add(sector);

            double radians = degrees * Math.PI / 180.0;
            double labelRadius = size * LabelRadiusRatio;
            double labelWidth = Math.Max(72, size * 0.30);
            double labelHeight = Math.Max(40, size * 0.145);
            var stack = new StackPanel
            {
                Width = labelWidth,
                Height = labelHeight,
                IsHitTestVisible = false,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            stack.Children.Add(new TextBlock
            {
                Text = displayName,
                FontSize = Math.Max(10.5, 12.5 * size / 472.0),
                FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.Brush("#FF6FC3FF"),
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 30
            });
            stack.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = Math.Max(11, 12.5 * size / 472.0),
                Foreground = UiTheme.Brush("#F2FFFFFF"),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 36,
                Margin = new Thickness(0, 2, 0, 0)
            });
            Canvas.SetLeft(stack, cx + Math.Cos(radians) * labelRadius - labelWidth / 2.0);
            Canvas.SetTop(stack, cy + Math.Sin(radians) * labelRadius - labelHeight / 2.0);
            Panel.SetZIndex(stack, 2);
            canvas.Children.Add(stack);
        }

        if (hasCenterOk)
        {
            double centerDiameter = innerRadius * 2.0;
            bool centerSelected = SelectedButton == RemoteButton.Ok;
            string centerLabel = Labels != null && Labels.TryGetValue(RemoteButton.Ok, out var okText) ? okText : string.Empty;
            string centerDisplayName = RemoteButtonMetadata.GetDisplayName(RemoteButton.Ok);
            string centerTooltip = string.IsNullOrEmpty(centerLabel) ? centerDisplayName : $"{centerDisplayName} · {centerLabel}";

            var centerEllipse = new Ellipse
            {
                Width = centerDiameter,
                Height = centerDiameter,
                Fill = centerSelected ? UiTheme.Brush("#CC1B3C5E") : Brushes.Transparent,
                Stroke = centerSelected ? UiTheme.Brush("#FF3399FF") : UiTheme.Brush("#24FFFFFF"),
                StrokeThickness = centerSelected ? 1.5 : 1,
                Cursor = Cursors.Hand,
                Tag = RemoteButton.Ok,
                ToolTip = centerTooltip
            };
            AutomationProperties.SetName(centerEllipse, centerTooltip);
            centerEllipse.MouseLeftButtonUp += OnSlotMouseUp;
            Canvas.SetLeft(centerEllipse, cx - innerRadius);
            Canvas.SetTop(centerEllipse, cy - innerRadius);
            Panel.SetZIndex(centerEllipse, centerSelected ? 1 : 0);
            canvas.Children.Add(centerEllipse);

            var centerContent = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Width = Math.Max(88, innerRadius * 1.78),
                IsHitTestVisible = false
            };
            centerContent.Children.Add(new TextBlock
            {
                Text = centerDisplayName,
                FontSize = Math.Max(10.5, 12.5 * size / 472.0),
                FontWeight = FontWeights.SemiBold,
                Foreground = UiTheme.Brush("#FF6FC3FF"),
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            centerContent.Children.Add(new TextBlock
            {
                Text = centerLabel,
                FontSize = Math.Max(10, 12.5 * size / 472.0),
                Foreground = UiTheme.Brush("#F2FFFFFF"),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 34,
                Margin = new Thickness(0, 2, 0, 0)
            });
            Children.Add(centerContent);
        }
        else
        {
            var center = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Width = Math.Max(110, size * 0.36),
                IsHitTestVisible = false
            };
            center.Children.Add(new TextBlock
            {
                Text = AppLocalization.Get("Wheel_Title"),
                FontSize = Math.Max(12, 13.5 * size / 472.0),
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
            if (ShowHint)
            {
                center.Children.Add(new TextBlock
                {
                    Text = AppLocalization.Get("Wheel_Scope"),
                    FontSize = 10.5,
                    Foreground = UiTheme.Brush("#B3FFFFFF"),
                    TextAlignment = TextAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }
            Children.Add(center);
        }
    }

    private void OnSlotMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: RemoteButton button })
        {
            e.Handled = true;
            ButtonClicked?.Invoke(button);
        }
    }

    private static StreamGeometry BuildSectorGeometry(
        double cx,
        double cy,
        double outerRadius,
        double innerRadius,
        double startDegrees,
        double endDegrees)
    {
        Point PointAt(double radius, double degrees)
        {
            double radians = degrees * Math.PI / 180.0;
            return new Point(cx + Math.Cos(radians) * radius, cy + Math.Sin(radians) * radius);
        }

        var startOuter = PointAt(outerRadius, startDegrees);
        var endOuter = PointAt(outerRadius, endDegrees);
        var endInner = PointAt(innerRadius, endDegrees);
        var startInner = PointAt(innerRadius, startDegrees);

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(startOuter, isFilled: true, isClosed: true);
            ctx.ArcTo(endOuter, new Size(outerRadius, outerRadius), 0, false, SweepDirection.Clockwise, true, false);
            ctx.LineTo(endInner, true, false);
            ctx.ArcTo(startInner, new Size(innerRadius, innerRadius), 0, false, SweepDirection.Counterclockwise, true, false);
        }
        geometry.Freeze();
        return geometry;
    }
}
