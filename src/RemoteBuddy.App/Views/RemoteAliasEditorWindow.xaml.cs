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

public enum AliasEditorSubject
{
    Remote,
    VoiceMode
}

public partial class RemoteAliasEditorWindow : Window
{
    private readonly AliasEditorSubject _subject;
    private readonly string _defaultName;

    public string? ResultAlias { get; private set; }

    public RemoteAliasEditorWindow(
        string? currentCustomName,
        string defaultName,
        AliasEditorSubject subject = AliasEditorSubject.Remote)
    {
        InitializeComponent();
        _subject = subject;
        _defaultName = defaultName;

        bool isVoiceMode = subject == AliasEditorSubject.VoiceMode;
        string idPrefix = isVoiceMode ? "voice-mode-alias" : "remote-alias";
        string title = AppLocalization.Get(isVoiceMode ? "VoiceMode_EditName" : "RemoteAlias_DialogTitle");
        Title = title;
        DialogTitleText.Text = title;
        DetailText.Text = AppLocalization.Format(
            isVoiceMode ? "VoiceMode_NameDetail" : "RemoteAlias_DialogDetail",
            defaultName);
        PlaceholderText.Text = isVoiceMode ? defaultName : AppLocalization.Get("RemoteAlias_Placeholder");

        AutomationProperties.SetName(AliasTextBox, AppLocalization.Get(isVoiceMode ? "VoiceMode_Name" : "RemoteAlias_FieldTitle"));
        AutomationProperties.SetAutomationId(AliasTextBox, $"{idPrefix}.text-field");
        AutomationProperties.SetAutomationId(RestoreDefaultButton, $"{idPrefix}.restore-default");
        AutomationProperties.SetAutomationId(CancelButton, $"{idPrefix}.cancel");
        AutomationProperties.SetAutomationId(SaveButton, $"{idPrefix}.save");

        string? normalizedExisting = RemoteDeviceNamePolicy.NormalizeAlias(currentCustomName);
        RestoreDefaultButton.Visibility = normalizedExisting != null ? Visibility.Visible : Visibility.Collapsed;
        AliasTextBox.Text = normalizedExisting ?? (isVoiceMode ? defaultName : string.Empty);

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

        string? normalized = RemoteDeviceNamePolicy.NormalizeAlias(AliasTextBox.Text);
        if (_subject == AliasEditorSubject.VoiceMode &&
            string.Equals(normalized, _defaultName, StringComparison.Ordinal))
        {
            normalized = null;
        }
        ResultAlias = normalized ?? string.Empty;
        DialogResult = true;
        Close();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
