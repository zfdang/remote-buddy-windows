// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.Resources;

internal static class UiTheme
{
    private static readonly Dictionary<string, string> LightColors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["#1E1E1E"] = "#F4F6F9", ["#252526"] = "#E9EDF2", ["#2D2D30"] = "#FFFFFF",
        ["#111"] = "#EDF1F5", ["#222"] = "#E0E6ED", ["#17191D"] = "#F2F5F8",
        ["#1A1D20"] = "#F0F3F7", ["#1B1D22"] = "#F1F4F8", ["#1D1F23"] = "#E7ECF2",
        ["#1F2328"] = "#EDF3FA", ["#202226"] = "#E8EDF3", ["#22252A"] = "#F0F3F7",
        ["#23252A"] = "#F2F5F8", ["#24262B"] = "#EEF2F6", ["#24272D"] = "#E8EDF3",
        ["#25272B"] = "#F1F4F8", ["#25272C"] = "#EDF1F5", ["#252A30"] = "#EEF2F6",
        ["#27292E"] = "#FFFFFF", ["#282B32"] = "#F2F5F8", ["#2A2D33"] = "#EBEFF4",
        ["#2D3036"] = "#E9EEF4", ["#1D1F24"] = "#E9EEF4", ["#333842"] = "#E8EDF4",
        ["#34373D"] = "#DFE5EE", ["#383B42"] = "#DFE5EE", ["#3B3F47"] = "#D5DDE7",
        ["#3C4048"] = "#CDD6E2", ["#3D4149"] = "#CDD6E2", ["#3E3E42"] = "#CED6E0",
        ["#3E4249"] = "#CED6E0", ["#333740"] = "#CED6E0", ["#454A54"] = "#BDC8D6",
        ["#494E59"] = "#B8C3D0", ["#4A5260"] = "#B8C3D0", ["#555555"] = "#ABB8C7",
        ["#FFF"] = "#172432", ["#FFFFFF"] = "#172432", ["#AAAAAA"] = "#526174",
        ["#A6ADB9"] = "#4E5E72", ["#AAB1BE"] = "#4E5E72", ["#BBBBBB"] = "#4E5E72",
        ["#CCC"] = "#405166", ["#888888"] = "#546478", ["#7A818D"] = "#546478",
        ["#D0D5DF"] = "#41546A", ["#D9FFFFFF"] = "#DA24364D", ["#E6FFFFFF"] = "#E623344A",
        ["#B3FFFFFF"] = "#B323344A", ["#38FFFFFF"] = "#4D657E9A",
        ["#EE1B1D22"] = "#F7FAFCFF", ["#FF24272D"] = "#FFF2F5F8", ["#FF2E323B"] = "#FFCDD7E4",
        ["#1B2B3F"] = "#E8F1FC", ["#1B3C5E"] = "#D9EAFF", ["#1D3E5E"] = "#DFEDFC",
        ["#1E2836"] = "#E7EFF9", ["#2F5987"] = "#81A8D3", ["#385373"] = "#7A9FCB",
        ["#4DA6FF"] = "#005B9B", ["#7BC3FF"] = "#075D99", ["#82C4FF"] = "#004B84",
        ["#88CCFF"] = "#075D99", ["#A9D7FF"] = "#005B9B", ["#83D8C4"] = "#09684F",
        ["#15281C"] = "#F0FAF4", ["#1C3827"] = "#E3F6E9", ["#2D6A42"] = "#5C9D73",
        ["#00CC66"] = "#087640", ["#00E676"] = "#087640", ["#44FF88"] = "#087640",
        ["#332200"] = "#FFF2D7", ["#2B1D00"] = "#FFF2D7", ["#3D2E18"] = "#FFF1D9",
        ["#242018"] = "#FCF8EE", ["#4A3E24"] = "#EEDCB8",
        ["#664400"] = "#B9812D", ["#8A5A1A"] = "#8A5A1A", ["#B87A28"] = "#986620",
        ["#E67E22"] = "#995209", ["#FF9900"] = "#965708", ["#FFAA33"] = "#85520A",
        ["#FFB347"] = "#85520A", ["#FFCC66"] = "#85520A", ["#FFD480"] = "#724607",
        ["#382326"] = "#FCECEE", ["#3D1818"] = "#FCE6E6", ["#663333"] = "#B66E72",
        ["#8A2D2D"] = "#B36267", ["#D07578"] = "#BC6F73", ["#FF4444"] = "#A3212A",
        ["#FF6666"] = "#A3212A", ["#FFD0D0"] = "#942530",
        ["#888A92A0"] = "#AA60758D", ["#FF9F43"] = "#995209",
        ["#3399FF"] = "#1A67AE", ["#CCFFFFFF"] = "#CC253346",
        ["#4682B4"] = "#406488", ["#CD853F"] = "#966125",
        ["#007ACC"] = "#005FA3", ["#0098FF"] = "#006EC2", ["#337AB7"] = "#235F90",
        ["#66000000"] = "#40657E9A",
        ["#666666"] = "#586677", ["#28007ACC"] = "#18005FA3",
        ["#38007ACC"] = "#28005FA3", ["#30FF9F43"] = "#22C06B12",
        ["#2A8A92A0"] = "#2260758D", ["#35FF9F43"] = "#28C06B12",
        ["#AB94FF"] = "#653DAA", ["#372951"] = "#F0E8FF"
    };

    private static readonly Dictionary<string, string> SharedColors = new()
    {
        ["PrimaryBackgroundBrush"] = "#1E1E1E",
        ["SidebarBackgroundBrush"] = "#252526",
        ["CardBackgroundBrush"] = "#2D2D30",
        ["AccentColorBrush"] = "#007ACC",
        ["PrimaryTextBrush"] = "#FFFFFF",
        ["SecondaryTextBrush"] = "#AAAAAA",
        ["BorderColorBrush"] = "#3E3E42",
        ["ButtonHoverBrush"] = "#1B3C5E"
    };

    private static readonly Dictionary<string, ThemeColor> ColorSources = new();
    private static bool? _isLight;

    internal static bool ResolveLight(ColorMode mode, bool systemIsLight) => mode switch
    {
        ColorMode.Light => true,
        ColorMode.Dark => false,
        _ => systemIsLight
    };

    internal static void Apply(Application application, ColorMode mode)
    {
        bool isLight = ResolveLight(mode, mode == ColorMode.System && ReadSystemLightPreference());
        if (_isLight == isLight) return;
        _isLight = isLight;

#pragma warning disable WPF0001 // Use the WPF Fluent palette for native controls and window chrome.
        application.ThemeMode = isLight ? ThemeMode.Light : ThemeMode.Dark;
#pragma warning restore WPF0001
        foreach (var (dark, light) in LightColors)
        {
            string value = isLight ? light : dark;
            UpdateBrush(application.Resources, ResourceKey(dark), value);
        }
        foreach (var (key, dark) in SharedColors)
            UpdateBrush(application.Resources, key, ResolveColor(dark));
    }

    internal static Brush Brush(string dark)
    {
        if (Application.Current is { } app && app.Dispatcher.CheckAccess() &&
            app.Resources[ResourceKey(dark)] is Brush brush)
            return brush;
        var fallback = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark));
        fallback.Freeze();
        return fallback;
    }

    private static string ResourceKey(string color) => $"Palette_{color[1..].ToUpperInvariant()}";

    private static string ResolveColor(string dark) =>
        _isLight == true && LightColors.TryGetValue(dark, out string? light) ? light : dark;

    private static void UpdateBrush(ResourceDictionary resources, string key, string value)
    {
        var color = (Color)ColorConverter.ConvertFromString(value);
        if (ColorSources.TryGetValue(key, out var source))
        {
            source.Color = color;
            return;
        }

        source = new ThemeColor { Color = color };
        ColorSources.Add(key, source);
        var brush = new SolidColorBrush();
        // An expression keeps brushes live even when WPF shares them in templates and bindings.
        BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty,
            new Binding(nameof(ThemeColor.Color)) { Source = source, Mode = BindingMode.OneWay });
        resources[key] = brush;
    }

    private sealed class ThemeColor : DependencyObject
    {
        public static readonly DependencyProperty ColorProperty =
            DependencyProperty.Register(nameof(Color), typeof(Color), typeof(ThemeColor));

        public Color Color
        {
            get => (Color)GetValue(ColorProperty);
            set => SetValue(ColorProperty, value);
        }
    }

    private static bool ReadSystemLightPreference()
    {
        const string key = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        try { return Registry.GetValue(key, "AppsUseLightTheme", 1) is not 0; }
        catch (System.Security.SecurityException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }
}

public sealed class ThemeBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string color && color.StartsWith('#') ? UiTheme.Brush(color) : value;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
