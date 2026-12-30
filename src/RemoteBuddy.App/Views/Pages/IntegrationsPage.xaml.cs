// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.Views.Pages;

public partial class IntegrationsPage : UserControl
{
    public IntegrationsPage() : this(null)
    {
    }

    internal IntegrationsPage(ResourceDictionary? testResources)
    {
        if (testResources != null)
        {
            Resources.MergedDictionaries.Add(testResources);
        }
        InitializeComponent();
    }

    private void OnModeMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnRenameModeClick(object sender, RoutedEventArgs e)
    {
        var card = (sender as FrameworkElement)?.DataContext as VoiceInputModeCardViewModel;
        if (card == null || DataContext is not IntegrationsViewModel vm) return;

        var dialog = new RemoteAliasEditorWindow(card.CustomName, card.DefaultName, AliasEditorSubject.VoiceMode);
        if (ShowModeDialog(dialog) == true)
        {
            vm.RenameMode(card.Index, dialog.ResultAlias);
        }
    }

    private bool? ShowModeDialog(Window dialog)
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
