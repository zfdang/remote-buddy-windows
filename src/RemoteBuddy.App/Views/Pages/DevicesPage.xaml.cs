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

    private void OnDeviceMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnPhotoClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: RemoteDevice { HasDeviceIllustration: true } device }) return;
        ShowDeviceDialog(new RemotePhotoWindow { DataContext = device });
    }

    private void OnEditAliasClick(object sender, RoutedEventArgs e)
    {
        var device = (sender as FrameworkElement)?.Tag as RemoteDevice
            ?? (sender as FrameworkElement)?.DataContext as RemoteDevice;
        if (device == null || DataContext is not DevicesViewModel vm) return;

        var dialog = new RemoteAliasEditorWindow(device.CustomName, device.DefaultDisplayName);
        if (ShowDeviceDialog(dialog) == true)
        {
            vm.UpdateDeviceCustomName(device, dialog.ResultAlias);
        }
    }

    private bool? ShowDeviceDialog(Window dialog)
    {
        var owner = Window.GetWindow(this);
        var mainVm = (owner?.DataContext ?? (Application.Current as App)?.MainViewModel
            ?? Application.Current?.MainWindow?.DataContext) as MainViewModel;
        bool wasModal = mainVm?.IsModalConfirmationOpen ?? false;
        if (owner != null)
        {
            dialog.Owner = owner;
        }

        if (mainVm != null) mainVm.IsModalConfirmationOpen = true;
        try
        {
            return dialog.ShowDialog();
        }
        finally
        {
            if (mainVm != null) mainVm.IsModalConfirmationOpen = wasModal;
        }
    }
}
