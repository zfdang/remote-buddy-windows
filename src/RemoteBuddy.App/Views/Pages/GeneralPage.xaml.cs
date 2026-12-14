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
        DataContextChanged += OnDataContextChanged;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        TryNotifyVisit();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsLoaded)
        {
            TryNotifyVisit();
        }
    }

    private void TryNotifyVisit()
    {
        if (_hasNotifiedVisit) return;
        if (DataContext is GeneralViewModel vm)
        {
            _hasNotifiedVisit = true;
            vm.OnPageOpened();
        }
    }
}
