// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using RemoteBuddy.App.ViewModels;

namespace RemoteBuddy.App.Views.Pages;

public partial class GeneralPage : UserControl
{
    private bool _hasNotifiedVisit;

    public GeneralPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_hasNotifiedVisit) return;
        _hasNotifiedVisit = true;
        if (DataContext is GeneralViewModel vm)
        {
            vm.OnPageOpened();
        }
    }
}
