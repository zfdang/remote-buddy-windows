// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.App.Views.Pages;

public partial class AppIntegrationPage : UserControl
{
    public AppIntegrationPage() : this(null)
    {
    }

    internal AppIntegrationPage(ResourceDictionary? testResources)
    {
        if (testResources != null)
        {
            Resources.MergedDictionaries.Add(testResources);
        }
        InitializeComponent();
    }

    private void OnAddCustomAppClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not AppIntegrationViewModel vm || sender is not Button button)
            return;

        var menu = new ContextMenu();

        var browseItem = new MenuItem
        {
            Header = AppLocalization.Get("AppInt_Custom_BrowseExe")
        };
        browseItem.Click += (_, _) => BrowseExecutableForCustomApp(vm);
        menu.Items.Add(browseItem);

        var installed = InstalledApplicationCatalog.GetInstalledApplications();
        menu.Items.Add(new Separator());

        var headerItem = new MenuItem
        {
            Header = AppLocalization.Get("AppInt_Custom_InstalledHeader"),
            IsEnabled = false
        };
        menu.Items.Add(headerItem);

        if (installed.Count == 0)
        {
            menu.Items.Add(new MenuItem
            {
                Header = AppLocalization.Get("AppInt_Custom_NoInstalledApps"),
                IsEnabled = false
            });
        }
        else
        {
            foreach (var app in installed)
            {
                var appItem = new MenuItem
                {
                    Header = app.DisplayName,
                    ToolTip = app.ExecutablePath
                };
                var capturedApp = app;
                appItem.Click += (_, _) =>
                {
                    string? processName = !string.IsNullOrWhiteSpace(capturedApp.ExecutablePath)
                        ? Path.GetFileNameWithoutExtension(capturedApp.ExecutablePath)
                        : null;
                    vm.AddCustomApp(
                        capturedApp.DisplayName,
                        processName,
                        capturedApp.ExecutablePath,
                        capturedApp.PackageFamilyName,
                        capturedApp.ApplicationUserModelId);
                };
                menu.Items.Add(appItem);
            }
        }

        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void BrowseExecutableForCustomApp(AppIntegrationViewModel vm)
    {
        var dialog = new OpenFileDialog
        {
            Title = AppLocalization.Get("Mapping_ChooseAppTitle"),
            Filter = AppLocalization.Get("Mapping_FilterExe"),
            CheckFileExists = true,
            Multiselect = false
        };

        var owner = Window.GetWindow(this);
        bool? picked = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        if (picked != true || string.IsNullOrWhiteSpace(dialog.FileName))
            return;

        string executablePath = dialog.FileName;
        string processName = Path.GetFileNameWithoutExtension(executablePath);
        string? pfn = InstalledApplicationCatalog.TryGetPackageFamilyName(executablePath);
        vm.AddCustomApp(processName, processName, executablePath, pfn, applicationUserModelId: null);
    }

    private void OnDeleteCustomAppClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not AppIntegrationViewModel vm ||
            sender is not Button { Tag: CustomAppIntegrationItemViewModel item })
        {
            return;
        }

        if (ModalConfirmationDialog.ConfirmWarning(
                this,
                AppLocalization.Format("AppInt_Custom_DeleteConfirm_Message", item.DisplayName),
                AppLocalization.Get("AppInt_Custom_DeleteConfirm_Title")))
        {
            vm.RemoveCustomIntegration(item);
        }
    }
}
