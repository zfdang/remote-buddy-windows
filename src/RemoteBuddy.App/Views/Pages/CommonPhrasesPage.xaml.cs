// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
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

    private void OnDeletePhraseClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not CommonPhrasesViewModel { CanDelete: true } vm) return;
        string? phraseId = vm.SelectedPhraseId;
        string label = !string.IsNullOrWhiteSpace(vm.EditLabel) ? vm.EditLabel.Trim() : (phraseId ?? string.Empty);
        if (ConfirmDestructiveAction(
                AppLocalization.Format("CommonPhrases_DeleteConfirmMsg", label),
                AppLocalization.Get("CommonPhrases_DeleteConfirmTitle")) &&
            string.Equals(vm.SelectedPhraseId, phraseId, StringComparison.Ordinal))
        {
            vm.DeletePhrase();
        }
    }

    private bool ConfirmDestructiveAction(string message, string title)
    {
        var owner = Window.GetWindow(this);
        var mainVm = (owner?.DataContext ?? (Application.Current as App)?.MainViewModel ?? Application.Current?.MainWindow?.DataContext) as MainViewModel;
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
