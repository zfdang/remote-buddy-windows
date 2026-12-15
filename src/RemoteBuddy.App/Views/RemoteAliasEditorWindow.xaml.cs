// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using RemoteBuddy.App.Resources;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.Views;

public partial class RemoteAliasEditorWindow : Window
{
    public string? ResultAlias { get; private set; }

    public RemoteAliasEditorWindow(string? currentCustomName, string defaultName)
    {
        InitializeComponent();

        DetailText.Text = AppLocalization.Format("RemoteAlias_DialogDetail", defaultName);
        string? normalizedExisting = RemoteDeviceNamePolicy.NormalizeAlias(currentCustomName);
        RestoreDefaultButton.Visibility = normalizedExisting != null ? Visibility.Visible : Visibility.Collapsed;
        AliasTextBox.Text = normalizedExisting ?? string.Empty;

        Loaded += OnLoaded;
        UpdateValidationState();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AliasTextBox.ApplyTemplate();
        if (AliasTextBox.Template?.FindName("DeleteButton", AliasTextBox) is DependencyObject deleteButton)
        {
            AutomationProperties.SetName(deleteButton, AppLocalization.Get("Common_Clear"));
        }
        AliasTextBox.Focus();
        AliasTextBox.SelectAll();
    }

    private void OnAliasTextChanged(object sender, TextChangedEventArgs e) => UpdateValidationState();

    private void UpdateValidationState()
    {
        string text = AliasTextBox.Text ?? string.Empty;
        PlaceholderText.Visibility = text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;

        int count = RemoteDeviceNamePolicy.GetAliasCharacterCount(text);
        bool isOverLimit = count > RemoteDeviceNamePolicy.MaximumAliasLength;

        if (isOverLimit)
        {
            ErrorText.Text = AppLocalization.Format("RemoteAlias_TooLong", RemoteDeviceNamePolicy.MaximumAliasLength);
            ErrorText.Visibility = Visibility.Visible;
        }
        else
        {
            ErrorText.Visibility = Visibility.Collapsed;
        }

        if (count > 0)
        {
            CounterText.Text = $"{count}/{RemoteDeviceNamePolicy.MaximumAliasLength}";
            CounterText.Visibility = Visibility.Visible;
            CounterText.Foreground = isOverLimit
                ? UiTheme.Brush("#FF6666")
                : (Application.Current?.TryFindResource("SecondaryTextBrush") as Brush ?? UiTheme.Brush("#AAAAAA"));
        }
        else
        {
            CounterText.Visibility = Visibility.Collapsed;
        }

        SaveButton.IsEnabled = !isOverLimit;
    }

    private void OnRestoreDefaultClick(object sender, RoutedEventArgs e)
    {
        ResultAlias = string.Empty;
        DialogResult = true;
        Close();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (RemoteDeviceNamePolicy.GetAliasCharacterCount(AliasTextBox.Text) > RemoteDeviceNamePolicy.MaximumAliasLength)
        {
            return;
        }

        ResultAlias = RemoteDeviceNamePolicy.NormalizeAlias(AliasTextBox.Text) ?? string.Empty;
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
