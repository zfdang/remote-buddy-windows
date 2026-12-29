// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.App.Views.Pages;

public partial class AboutPage : UserControl
{
    private static readonly SolidColorBrush WeChatAccent = CreateFrozenBrush("#08B85C");
    private static readonly SolidColorBrush AlipayAccent = CreateFrozenBrush("#1778FF");

    private string? _activeSponsorQr;
    private BitmapImage? _weChatPopupImage;
    private BitmapImage? _alipayPopupImage;

    public AboutPage() : this(null)
    {
    }

    internal AboutPage(ResourceDictionary? testResources)
    {
        if (testResources != null)
        {
            Resources.MergedDictionaries.Add(testResources);
        }
        InitializeComponent();
        Unloaded += OnUnloaded;
    }

    internal string? ActiveSponsorQr => _activeSponsorQr;

    internal void ToggleSponsorQr(string kind)
    {
        if (string.Equals(_activeSponsorQr, kind, StringComparison.Ordinal))
        {
            SponsorQrPopup.IsOpen = false;
            _activeSponsorQr = null;
            return;
        }

        if (string.Equals(kind, "wechat", StringComparison.Ordinal))
        {
            _weChatPopupImage ??= LoadPopupQrImage("WeChatSponsorQR.png");
            SponsorQrPopup.PlacementTarget = WeChatSponsorQrButton;
            SponsorPopupTitle.Text = AppLocalization.Get("About_Sponsor_WeChat");
            SponsorPopupAccentDot.Fill = WeChatAccent;
            SponsorPopupImage.Source = _weChatPopupImage;
        }
        else if (string.Equals(kind, "alipay", StringComparison.Ordinal))
        {
            _alipayPopupImage ??= LoadPopupQrImage("AlipaySponsorQR.png");
            SponsorQrPopup.PlacementTarget = AlipaySponsorQrButton;
            SponsorPopupTitle.Text = AppLocalization.Get("About_Sponsor_Alipay");
            SponsorPopupAccentDot.Fill = AlipayAccent;
            SponsorPopupImage.Source = _alipayPopupImage;
        }
        else
        {
            return;
        }

        _activeSponsorQr = kind;
        SponsorQrPopup.IsOpen = true;
    }

    private void OnWeChatSponsorQrClick(object sender, RoutedEventArgs e) => ToggleSponsorQr("wechat");

    private void OnAlipaySponsorQrClick(object sender, RoutedEventArgs e) => ToggleSponsorQr("alipay");

    private void OnSponsorQrPopupClosed(object? sender, EventArgs e)
    {
        _activeSponsorQr = null;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        SponsorQrPopup.IsOpen = false;
        _activeSponsorQr = null;
    }

    private static BitmapImage LoadPopupQrImage(string fileName)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.UriSource = new Uri($"pack://application:,,,/RemoteBuddy.App;component/Resources/{fileName}", UriKind.Absolute);
        image.DecodePixelWidth = 440;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }
}
