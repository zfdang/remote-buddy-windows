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

    private void OnEditVoiceModeNameClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not IntegrationsViewModel vm ||
            sender is not Button { DataContext: VoiceInputModeCardViewModel row } ||
            vm.ModeForRename(row.Index) is not { } mode) return;

        var dialog = new RemoteAliasEditorWindow(mode.Name, VoiceInputMode.DefaultName(mode.Tool, mode.Shortcut),
            AliasEditorSubject.VoiceMode) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true)
            vm.RenameMode(row.Index, mode, dialog.ResultAlias);
    }

    internal IntegrationsPage(ResourceDictionary? testResources)
    {
        if (testResources != null)
        {
            Resources.MergedDictionaries.Add(testResources);
        }
        InitializeComponent();
    }
}
