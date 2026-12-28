// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;

namespace RemoteBuddy.App.Views.Controls;

/// <summary>
/// Lays out the key picker, right-aligned restore action, and free-width description in one row.
/// The restore action is capped to half of the width left after the picker so long labels never
/// crowd out the description, while short or hidden labels let the description use the free width.
/// </summary>
public sealed class DetailHeaderPanel : Panel
{
    private const double PickerMaxWidth = 210;

    protected override Size MeasureOverride(Size availableSize)
    {
        var visible = Children.OfType<UIElement>()
            .Where(child => child.Visibility != Visibility.Collapsed)
            .ToArray();
        if (visible.Length == 0) return new Size(0, 0);

        var picker = visible[0];
        var restore = visible.Length >= 3 ? visible[1] : null;
        var description = visible.Length >= 3 ? visible[2] : (visible.Length == 2 ? visible[1] : null);

        picker.Measure(availableSize);
        double pickerWidth = Math.Min(picker.DesiredSize.Width, PickerMaxWidth);
        double width = double.IsFinite(availableSize.Width) ? availableSize.Width : double.PositiveInfinity;
        double free = double.IsPositiveInfinity(width)
            ? double.PositiveInfinity
            : Math.Max(0, width - pickerWidth);

        double restoreWidth = 0;
        if (restore != null)
        {
            double restoreCap = double.IsPositiveInfinity(free) ? double.PositiveInfinity : free * 0.5;
            restore.Measure(new Size(restoreCap, availableSize.Height));
            restoreWidth = Math.Min(restore.DesiredSize.Width, restoreCap);
        }

        double descriptionWidth = double.IsPositiveInfinity(free)
            ? double.PositiveInfinity
            : Math.Max(0, free - restoreWidth);
        description?.Measure(new Size(descriptionWidth, availableSize.Height));

        double height = Math.Max(
            picker.DesiredSize.Height,
            Math.Max(restore?.DesiredSize.Height ?? 0, description?.DesiredSize.Height ?? 0));
        double desiredWidth = double.IsPositiveInfinity(width)
            ? pickerWidth + restoreWidth + (description?.DesiredSize.Width ?? 0)
            : width;
        return new Size(desiredWidth, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var visible = Children.OfType<UIElement>()
            .Where(child => child.Visibility != Visibility.Collapsed)
            .ToArray();
        if (visible.Length == 0) return finalSize;

        var picker = visible[0];
        var restore = visible.Length >= 3 ? visible[1] : null;
        var description = visible.Length >= 3 ? visible[2] : (visible.Length == 2 ? visible[1] : null);

        double pickerWidth = Math.Min(picker.DesiredSize.Width, PickerMaxWidth);
        double free = Math.Max(0, finalSize.Width - pickerWidth);

        double restoreWidth = restore == null ? 0 : Math.Min(restore.DesiredSize.Width, free * 0.5);

        picker.Arrange(new Rect(0, 0, pickerWidth, finalSize.Height));
        description?.Arrange(new Rect(
            pickerWidth, 0, Math.Max(0, free - restoreWidth), finalSize.Height));
        restore?.Arrange(new Rect(
            finalSize.Width - restoreWidth, 0, restoreWidth, finalSize.Height));
        return finalSize;
    }
}
