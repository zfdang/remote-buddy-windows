// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.Views.Pages;

public partial class DevicesPage : UserControl
{
    public DevicesPage() : this(null)
    {
    }

    internal DevicesPage(ResourceDictionary? testResources)
    {
        if (testResources != null)
        {
            Resources.MergedDictionaries.Add(testResources);
        }
        InitializeComponent();
    }

    private void OnEditAliasClick(object sender, RoutedEventArgs e)
    {
        var device = (sender as FrameworkElement)?.Tag as RemoteDevice
            ?? (sender as FrameworkElement)?.DataContext as RemoteDevice;
        if (device == null || DataContext is not DevicesViewModel vm) return;

        var owner = Window.GetWindow(this);
        var mainVm = (owner?.DataContext ?? (Application.Current as App)?.MainViewModel ?? Application.Current?.MainWindow?.DataContext) as MainViewModel;
        var dialog = new RemoteAliasEditorWindow(device.CustomName, device.DefaultDisplayName);
        if (owner != null)
        {
            dialog.Owner = owner;
        }

        if (mainVm != null) mainVm.IsModalConfirmationOpen = true;
        try
        {
            if (dialog.ShowDialog() == true)
            {
                vm.UpdateDeviceCustomName(device, dialog.ResultAlias);
            }
        }
        finally
        {
            if (mainVm != null) mainVm.IsModalConfirmationOpen = false;
        }
    }
}
