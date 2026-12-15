// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Diagnostics;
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

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not CommonPhrasesViewModel vm) return;
        var dialog = new OpenFileDialog
        {
            Title = AppLocalization.Get("CommonPhrases_ImportDialogTitle"),
            Filter = AppLocalization.Get("CommonPhrases_JsonFilter"),
            CheckFileExists = true,
            Multiselect = false
        };
        var owner = Window.GetWindow(this);
        bool? picked = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        if (picked != true || string.IsNullOrWhiteSpace(dialog.FileName)) return;

        if (!ModalConfirmationDialog.ConfirmWarning(
                this,
                AppLocalization.Get("CommonPhrases_ImportHint"),
                AppLocalization.Get("CommonPhrases_ImportDialogTitle")))
        {
            return;
        }

        ((Button)sender).IsEnabled = false;
        try
        {
            await vm.ImportFileAsync(dialog.FileName);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to import common phrases file", ex, nameof(CommonPhrasesPage));
            vm.StatusMessage = AppLocalization.Get("CommonPhrases_ImportReadFailed");
            vm.IsStatusError = true;
        }
        finally
        {
            ((Button)sender).IsEnabled = true;
        }
    }

    private async void OnExportClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not CommonPhrasesViewModel vm) return;
        var dialog = new SaveFileDialog
        {
            Title = AppLocalization.Get("CommonPhrases_ExportDialogTitle"),
            Filter = AppLocalization.Get("CommonPhrases_JsonFilter"),
            FileName = "common-phrases.json"
        };
        var owner = Window.GetWindow(this);
        bool? picked = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        if (picked != true || string.IsNullOrWhiteSpace(dialog.FileName)) return;

        if (!ModalConfirmationDialog.ConfirmWarning(
                this,
                AppLocalization.Get("CommonPhrases_ImportHint"),
                AppLocalization.Get("CommonPhrases_ImportDialogTitle")))
        {
            return;
        }

        ((Button)sender).IsEnabled = false;
        try
        {
            await vm.ExportFileAsync(dialog.FileName);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLogger.Error("Failed to export common phrases file", ex, nameof(CommonPhrasesPage));
            vm.StatusMessage = AppLocalization.Get("CommonPhrases_ExportWriteFailed");
            vm.IsStatusError = true;
        }
        finally
        {
            ((Button)sender).IsEnabled = true;
        }
    }
}
