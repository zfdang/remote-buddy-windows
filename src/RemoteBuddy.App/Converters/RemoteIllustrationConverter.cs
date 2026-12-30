// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Concurrent;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace RemoteBuddy.App.Converters;

public sealed class RemoteIllustrationConverter : IValueConverter
{
    private static readonly ConcurrentDictionary<(string Path, int Height), BitmapImage> Images = new();

    public int DecodePixelHeight { get; set; } = 384;

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string path || string.IsNullOrWhiteSpace(path)) return DependencyProperty.UnsetValue;

        return Images.GetOrAdd((path, DecodePixelHeight), static key =>
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri("pack://application:,,,/RemoteBuddy.App;component" + key.Path);
            image.DecodePixelHeight = key.Height;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        });
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
