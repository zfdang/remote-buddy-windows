// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls.Primitives;

namespace RemoteBuddy.App.Views.Controls;

/// <summary>Keep shortcut labels legible as the detail pane changes width.</summary>
public sealed class ActionTilePanel : UniformGrid
{
    protected override Size MeasureOverride(Size availableSize)
    {
        int columns = Math.Clamp((int)(availableSize.Width / 164), 1, 5);
        Columns = Math.Min(columns, Math.Max(1, InternalChildren.Count));
        return base.MeasureOverride(availableSize);
    }
}
