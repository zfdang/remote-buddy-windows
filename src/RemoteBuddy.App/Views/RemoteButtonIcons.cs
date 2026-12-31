// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;

namespace RemoteBuddy.App.Views;

internal static class RemoteButtonIcons
{
    // Coordinates are in a 24 by 24 square. Each drawing is shared by all instances.
    private static readonly IReadOnlyDictionary<string, Geometry> Shapes =
        new Dictionary<string, Geometry>
        {
            ["up"] = Geometry.Parse("M5,15 L12,8 19,15"),
            ["down"] = Geometry.Parse("M5,9 L12,16 19,9"),
            ["left"] = Geometry.Parse("M15,5 L8,12 15,19"),
            ["right"] = Geometry.Parse("M9,5 L16,12 9,19"),
            ["arrowUp"] = Geometry.Parse("M12,20 V4 M5,11 L12,4 19,11"),
            ["arrowDown"] = Geometry.Parse("M12,4 V20 M5,13 L12,20 19,13"),
            ["arrowLeft"] = Geometry.Parse("M20,12 H4 M11,5 L4,12 11,19"),
            ["arrowRight"] = Geometry.Parse("M4,12 H20 M13,5 L20,12 13,19"),
            ["triangleUp"] = Geometry.Parse("M3,18 L12,4 21,18 Z"),
            ["triangleDown"] = Geometry.Parse("M3,6 L12,20 21,6 Z"),
            ["triangleLeft"] = Geometry.Parse("M18,3 L4,12 18,21 Z"),
            ["triangleRight"] = Geometry.Parse("M6,3 L20,12 6,21 Z"),
            ["home"] = Geometry.Parse("M2,11 L12,2 22,11 H19 V21 H14 V15 H10 V21 H5 V11 Z"),
            ["homeOutline"] = Geometry.Parse("M2,11 L12,3 22,11 M5,10 V21 H10 V15 H14 V21 H19 V10"),
            ["menu"] = Geometry.Parse("M4,6 H20 M4,12 H20 M4,18 H20"),
            ["menuList"] = Geometry.Parse("M3,4 H21 V20 H3 Z M7,8 H17 M7,12 H17 M7,16 H17"),
            ["power"] = Geometry.Parse("M12,2 V12 M6,5 A9,9 0 1 0 18,5"),
            ["mute"] = Geometry.Parse("M3,9 H7 L12,5 V19 L7,15 H3 Z M16,9 L22,15 M22,9 L16,15"),
            ["input"] = Geometry.Parse("M12,4 H21 V20 H12 M2,12 H16 M11,7 L16,12 11,17"),
            ["playPause"] = Geometry.Parse("M3,5 L14,12 3,19 Z M17,5 V19 M21,5 V19"),
            ["back"] = Geometry.Parse("M20,6 V12 H4 M10,6 L4,12 10,18"),
            ["star"] = Geometry.Parse("M12,2 L15,9 22,9 16,14 18,22 12,17 6,22 8,14 2,9 9,9 Z"),
            ["mic"] = Geometry.Parse("M12,3 A3,3 0 0 0 9,6 V12 A3,3 0 0 0 15,12 V6 A3,3 0 0 0 12,3 Z M6,11 A6,6 0 0 0 18,11 M12,17 V21 M9,21 H15"),
            ["plus"] = Geometry.Parse("M12,5 V19 M5,12 H19"),
            ["minus"] = Geometry.Parse("M5,12 H19"),
            ["pageUp"] = Geometry.Parse("M12,4 V18 M6,10 L12,4 18,10 M6,20 H18"),
            ["pageDown"] = Geometry.Parse("M12,20 V6 M6,14 L12,20 18,14 M6,4 H18")
        };

    public static FrameworkElement Create(RemoteButton button, double size, Brush foreground) =>
        Create(null, button, size, foreground);

    public static FrameworkElement Create(RemoteModelType? model, RemoteButton button, double size, Brush foreground)
    {
        bool xiaomi = model is RemoteModelType.XiaomiRC001 or RemoteModelType.XiaomiRC003;
        bool g10 = model == RemoteModelType.G10SProBT;
        string? shape = button switch
        {
            RemoteButton.Up => g10 ? "triangleUp" : xiaomi ? "up" : "arrowUp",
            RemoteButton.Down => g10 ? "triangleDown" : xiaomi ? "down" : "arrowDown",
            RemoteButton.Left => g10 ? "triangleLeft" : xiaomi ? "left" : "arrowLeft",
            RemoteButton.Right => g10 ? "triangleRight" : xiaomi ? "right" : "arrowRight",
            RemoteButton.Home => xiaomi || g10 ? "homeOutline" : "home",
            RemoteButton.Menu => g10 ? "menuList" : "menu",
            RemoteButton.Power => "power",
            RemoteButton.Mute => "mute",
            RemoteButton.Input => "input",
            RemoteButton.PlayPause => "playPause",
            RemoteButton.Custom => "star",
            RemoteButton.Back => "back",
            RemoteButton.Voice => "mic",
            RemoteButton.PageUp => "pageUp",
            RemoteButton.PageDown => "pageDown",
            _ => null
        };

        if (shape is null)
        {
            string text = button switch
            {
                RemoteButton.Ok => "OK",
                RemoteButton.VolumeUp => "+",
                RemoteButton.VolumeDown => "−",
                RemoteButton.PageUp => "▴\nPAGE",
                RemoteButton.PageDown => "PAGE\n▾",
                RemoteButton.Delete => "DEL",
                RemoteButton.LiveTv => "TV",
                RemoteButton.Netflix => "N",
                _ => RemoteButtonMetadata.GetShortGlyph(button)
            };
            double fontSize = button is RemoteButton.PageUp or RemoteButton.PageDown ? size * 0.38 :
                text.Length > 2 ? size * 0.56 : size * 0.82;
            return new TextBlock
            {
                Text = text,
                FontSize = fontSize,
                FontWeight = FontWeights.SemiBold,
                Foreground = foreground,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        return CreateShape(shape, size, foreground);
    }

    internal static FrameworkElement CreateShape(string shapeKey, double size, Brush foreground)
    {
        bool filled = shapeKey.StartsWith("triangle", StringComparison.Ordinal) || shapeKey is "home" or "star";
        var drawing = new GeometryDrawing(
            filled ? foreground : null,
            filled ? null : new Pen(foreground, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round },
            Shapes[shapeKey]);
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
        group.Children.Add(drawing);
        return new Image
        {
            Source = new DrawingImage(group),
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
    }
}
