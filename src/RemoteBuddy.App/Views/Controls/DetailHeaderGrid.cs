// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;

namespace RemoteBuddy.App.Views.Controls;

/// <summary>Keep the restore action compact when short or hidden while capping long labels to half of the remaining header width.</summary>
public sealed class DetailHeaderGrid : Grid
{
    protected override Size MeasureOverride(Size constraint)
    {
        if (ColumnDefinitions.Count >= 3)
        {
            double remaining = double.IsFinite(constraint.Width)
                ? Math.Max(0, constraint.Width - 210)
                : double.PositiveInfinity;
            ColumnDefinitions[2].MaxWidth = double.IsFinite(remaining)
                ? remaining * 0.5
                : double.PositiveInfinity;
        }
        return base.MeasureOverride(constraint);
    }
}
