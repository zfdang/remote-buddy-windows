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
    public MappingOverrideBadge()
    {
        Width = 18;
        Height = 16;
        VerticalAlignment = VerticalAlignment.Center;
        Background = Brushes.Transparent;
        var hint = new Binding("[Canvas_GlobalOverrideTip]")
        {
            Source = LocalizationProxy.Instance,
            Mode = BindingMode.OneWay
        };
        SetBinding(ToolTipProperty, hint);
        SetBinding(AutomationProperties.NameProperty, hint);
        Child = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 2,6 L 9,2 16,6 9,10 Z M 2,10 L 9,14 16,10"),
            Stroke = UiTheme.Brush("#FFB347"),
            StrokeThickness = 1.5,
            StrokeLineJoin = PenLineJoin.Round
        };
    }
}
