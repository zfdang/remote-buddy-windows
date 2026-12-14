// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using RemoteBuddy.App.ViewModels;

namespace RemoteBuddy.App.Services;

internal static class ModalConfirmationDialog
{
    /// <summary>
    /// Shows a warning Yes/No modal dialog (defaulting to No) while suppressing remote button dispatch.
    /// </summary>
    internal static bool ConfirmWarning(DependencyObject? source, string message, string title)
    {
        var owner = source != null ? Window.GetWindow(source) : Application.Current?.MainWindow;
        var mainVm = (owner?.DataContext
            ?? (Application.Current as App)?.MainViewModel
            ?? Application.Current?.MainWindow?.DataContext) as MainViewModel;

        if (mainVm != null) mainVm.IsModalConfirmationOpen = true;
        MessageBoxResult result;
        try
        {
            result = owner == null
                ? MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                : MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        }
        finally
        {
            if (mainVm != null) mainVm.IsModalConfirmationOpen = false;
        }
        return result == MessageBoxResult.Yes;
    }
}
