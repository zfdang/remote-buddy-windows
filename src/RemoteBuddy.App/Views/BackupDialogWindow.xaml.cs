// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using Microsoft.Win32;
using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.App.Views;

public partial class BackupDialogWindow : Window
{
    private readonly BackupDialogViewModel _viewModel;

    public bool ImportSucceeded => _viewModel.ImportSucceeded;

    public BackupDialogWindow(BackupDialogViewModel viewModel)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
    }

    private void OnSelectAllExportScopesClick(object sender, RoutedEventArgs e) => _viewModel.SelectAllExportScopes();
    private void OnSelectNoExportScopesClick(object sender, RoutedEventArgs e) => _viewModel.SelectNoExportScopes();
    private void OnSelectAllImportScopesClick(object sender, RoutedEventArgs e) => _viewModel.SelectAllImportScopes();
    private void OnSelectNoImportScopesClick(object sender, RoutedEventArgs e) => _viewModel.SelectNoImportScopes();

    private void OnSaveToFileClick(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanExport) return;
        var dialog = new SaveFileDialog
        {
            Title = _viewModel.WindowTitle,
            Filter = AppLocalization.Get("CommonPhrases_JsonFilter"),
            FileName = _viewModel.DefaultFileName
        };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FileName))
        {
            _viewModel.SaveExportToFile(dialog.FileName);
        }
    }

    private void OnCopyJsonClick(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanExport) return;
        try
        {
            Clipboard.SetText(_viewModel.ExportJsonText);
            _viewModel.MarkCopied();
        }
        catch
        {
            _viewModel.MarkClipboardError();
        }
    }

    private void OnChooseFileClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = _viewModel.WindowTitle,
            Filter = AppLocalization.Get("CommonPhrases_JsonFilter"),
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FileName))
        {
            _viewModel.LoadFromFile(dialog.FileName);
        }
    }

    private void OnPasteClipboardClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard.ContainsText())
            {
                _viewModel.PastedJsonText = Clipboard.GetText();
                _viewModel.ParsePastedText();
            }
        }
        catch
        {
            _viewModel.MarkClipboardError();
        }
    }

    private void OnParsePastedClick(object sender, RoutedEventArgs e)
    {
        _viewModel.ParsePastedText();
    }

    private void OnConfirmImportClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.ConfirmImport())
        {
            DialogResult = true;
            Close();
        }
    }

    private void OnShareActionClick(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanShare) return;
        try
        {
            Clipboard.SetText(_viewModel.ExportJsonText);
        }
        catch
        {
            // Clipboard write is a prerequisite for opening Discussions so we never mislead the user.
            _viewModel.MarkClipboardError();
            return;
        }

        string url = _viewModel.BuildShareUrl();
        AppLinks.OpenExternalUrl(url);
        _viewModel.MarkShareOpened();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
