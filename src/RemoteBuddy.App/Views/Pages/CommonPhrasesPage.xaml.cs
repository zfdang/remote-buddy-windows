// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.Views.Pages;

public partial class CommonPhrasesPage : UserControl
{
    public CommonPhrasesPage()
    {
        InitializeComponent();
    }

    private void OnPadButtonClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is CommonPhrasesViewModel vm && sender is Button { Tag: RemoteButton button })
        {
            vm.SelectPosition(button);
        }
    }

    private void OnPhraseRowClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is CommonPhrasesViewModel vm && sender is Button { Tag: string id })
        {
            vm.ChoosePhrase(id);
        }
    }

    private void OnClearSearchClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is CommonPhrasesViewModel vm)
        {
            vm.SearchText = string.Empty;
        }
        SearchTextBox.Focus();
    }

    private void OnDeletePhraseClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not CommonPhrasesViewModel { CanDelete: true } vm) return;
        string? phraseId = vm.SelectedPhraseId;
        string label = vm.SelectedPhraseLabel;
        if (ModalConfirmationDialog.ConfirmWarning(
                this,
                AppLocalization.Format("CommonPhrases_DeleteConfirmMsg", label),
                AppLocalization.Get("CommonPhrases_DeleteConfirmTitle")) &&
            string.Equals(vm.SelectedPhraseId, phraseId, StringComparison.Ordinal))
        {
            vm.DeletePhrase();
        }
    }

    private void OnBackupMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnBackupExportClick(object sender, RoutedEventArgs e)
    {
        OpenBackupDialog(BackupDialogMode.Export);
    }

    private void OnBackupImportClick(object sender, RoutedEventArgs e)
    {
        OpenBackupDialog(BackupDialogMode.Import);
    }

    private void OnBackupShareClick(object sender, RoutedEventArgs e)
    {
        OpenBackupDialog(BackupDialogMode.Share);
    }

    private void OpenBackupDialog(BackupDialogMode mode)
    {
        if (DataContext is not CommonPhrasesViewModel { CanOpenBackup: true, SelectedDevice: { } device } vm) return;

        var owner = Window.GetWindow(this);
        var mainVm = owner?.DataContext as MainViewModel;
        var dialogVm = BackupDialogViewModel.ForPhrases(
            vm.Store,
            device,
            mode);
        var dialog = new BackupDialogWindow(dialogVm);
        if (owner != null)
        {
            dialog.Owner = owner;
        }

        if (mainVm != null)
        {
            mainVm.IsModalConfirmationOpen = true;
        }
        try
        {
            if (dialog.ShowDialog() == true && dialog.ImportSucceeded)
            {
                vm.OnBackupImported();
            }
        }
        finally
        {
            if (mainVm != null)
            {
                mainVm.IsModalConfirmationOpen = false;
            }
        }
    }
}
