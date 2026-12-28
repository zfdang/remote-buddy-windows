// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;

namespace RemoteBuddy.App.Views.Controls;

/// <summary>
/// Wraps children into rows with uniform spacing and clamps each child's width
/// to the available container width to prevent horizontal overflow.
/// </summary>
public sealed class ClampedWrapPanel : Panel
{
    public static readonly DependencyProperty HorizontalSpacingProperty =
        DependencyProperty.Register(
            nameof(HorizontalSpacing),
            typeof(double),
            typeof(ClampedWrapPanel),
            new FrameworkPropertyMetadata(6d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty VerticalSpacingProperty =
        DependencyProperty.Register(
            nameof(VerticalSpacing),
            typeof(double),
            typeof(ClampedWrapPanel),
            new FrameworkPropertyMetadata(6d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double HorizontalSpacing
    {
        get => (double)GetValue(HorizontalSpacingProperty);
        set => SetValue(HorizontalSpacingProperty, value);
    }

    public double VerticalSpacing
    {
        get => (double)GetValue(VerticalSpacingProperty);
        set => SetValue(VerticalSpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double hSpacing = HorizontalSpacing;
        double vSpacing = VerticalSpacing;
        double maxWidth = double.IsFinite(availableSize.Width) ? availableSize.Width : double.PositiveInfinity;

        double rowWidth = 0;
        double rowHeight = 0;
        double totalWidth = 0;
        double totalHeight = 0;
        bool hasInRow = false;

        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            child.Measure(new Size(maxWidth, double.PositiveInfinity));
            double childWidth = double.IsFinite(maxWidth)
                ? Math.Min(child.DesiredSize.Width, maxWidth)
                : child.DesiredSize.Width;
            double childHeight = child.DesiredSize.Height;

            double needed = hasInRow ? rowWidth + hSpacing + childWidth : childWidth;
            if (hasInRow && needed > maxWidth)
            {
                totalWidth = Math.Max(totalWidth, rowWidth);
                totalHeight += rowHeight + vSpacing;
                rowWidth = childWidth;
                rowHeight = childHeight;
            }
            else
            {
                rowWidth = needed;
                rowHeight = Math.Max(rowHeight, childHeight);
                hasInRow = true;
            }
        }

        if (hasInRow)
        {
            totalWidth = Math.Max(totalWidth, rowWidth);
            totalHeight += rowHeight;
        }

        return new Size(totalWidth, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double hSpacing = HorizontalSpacing;
        double vSpacing = VerticalSpacing;
        double maxWidth = double.IsFinite(finalSize.Width) ? finalSize.Width : double.PositiveInfinity;

        var rows = new List<(List<(UIElement Child, double Width, double Height)> Items, double Height)>();
        var currentItems = new List<(UIElement Child, double Width, double Height)>();
        double rowWidth = 0;
        double rowHeight = 0;

        foreach (UIElement child in InternalChildren)
        {
            if (child.Visibility == Visibility.Collapsed) continue;
            double childWidth = double.IsFinite(maxWidth)
                ? Math.Min(child.DesiredSize.Width, maxWidth)
                : child.DesiredSize.Width;
            double childHeight = child.DesiredSize.Height;

            double needed = currentItems.Count == 0 ? childWidth : rowWidth + hSpacing + childWidth;
            if (currentItems.Count > 0 && needed > maxWidth)
            {
                rows.Add((currentItems, rowHeight));
                currentItems = [(child, childWidth, childHeight)];
                rowWidth = childWidth;
                rowHeight = childHeight;
            }
            else
            {
                currentItems.Add((child, childWidth, childHeight));
                rowWidth = needed;
                rowHeight = Math.Max(rowHeight, childHeight);
            }
        }

        if (currentItems.Count > 0)
        {
            rows.Add((currentItems, rowHeight));
        }

        double y = 0;
        foreach (var (items, height) in rows)
        {
            double x = 0;
            foreach (var (child, childWidth, childHeight) in items)
            {
                double offsetY = y + (height - childHeight) / 2;
                child.Arrange(new Rect(x, offsetY, childWidth, childHeight));
                x += childWidth + hSpacing;
            }
            y += height + vSpacing;
        }

        return finalSize;
    }
}
