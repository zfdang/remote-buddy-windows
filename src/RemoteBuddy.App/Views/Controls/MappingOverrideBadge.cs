// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using RemoteBuddy.App.Resources;

namespace RemoteBuddy.App.Views.Controls;

public sealed class MappingOverrideBadge : Border
{
    public const double DefaultHitWidth = 24;
    public const double DefaultHitHeight = 22;
    public const int TooltipInitialShowDelayMs = 50;

    private static readonly Brush HoverBackground = UiTheme.Brush("#24FFB347");

    public MappingOverrideBadge()
    {
        Width = DefaultHitWidth;
        Height = DefaultHitHeight;
        CornerRadius = new CornerRadius(5);
        VerticalAlignment = VerticalAlignment.Center;
        Background = Brushes.Transparent;
        var hint = new Binding("[Canvas_GlobalOverrideTip]")
        {
            Source = LocalizationProxy.Instance,
            Mode = BindingMode.OneWay
        };
        SetBinding(ToolTipProperty, hint);
        SetBinding(AutomationProperties.NameProperty, hint);
        ToolTipService.SetInitialShowDelay(this, TooltipInitialShowDelayMs);
        ToolTipService.SetBetweenShowDelay(this, TooltipInitialShowDelayMs);
        ToolTipService.SetShowDuration(this, 10000);
        MouseEnter += (_, _) =>
        {
            if (IsHitTestVisible) Background = HoverBackground;
        };
        MouseLeave += (_, _) => Background = Brushes.Transparent;
        Child = new System.Windows.Shapes.Path
        {
            Width = 18,
            Height = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Data = Geometry.Parse("M 2,6 L 9,2 16,6 9,10 Z M 2,10 L 9,14 16,10"),
            Stroke = UiTheme.Brush("#FFB347"),
            StrokeThickness = 1.5,
            StrokeLineJoin = PenLineJoin.Round
        };
    }
}
