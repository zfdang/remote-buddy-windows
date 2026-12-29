// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.App.Views.Pages;

public partial class AppIntegrationPage : UserControl
{
    private bool _isLoadingAppsMenu;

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
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is AppIntegrationViewModel oldVm &&
            oldVm.PickNativeVoiceShortcutHandler == PickNativeVoiceShortcut)
        {
            oldVm.PickNativeVoiceShortcutHandler = null;
        }
        if (e.NewValue is AppIntegrationViewModel newVm)
        {
            newVm.PickNativeVoiceShortcutHandler = PickNativeVoiceShortcut;
        }
    }

    private void OnDetailsVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement { IsVisible: true, Parent: FrameworkElement row } details)
        {
            // Wait for the previous row to collapse and the new row to be measured.
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
            {
                if (details.IsVisible)
                    row.BringIntoView();
            }));
        }
    }

    private string? PickNativeVoiceShortcut(AppIntegrationEntryViewModel item, string? initialShortcut)
    {
        var picker = new ShortcutPickerWindow(
            initialShortcut: initialShortcut,
            titleOverride: AppLocalization.Format("AppInt_VoiceMode_SheetTitle", item.DisplayName),
            subtitleOverride: AppLocalization.Get("AppInt_VoiceMode_SheetSubtitle"));
        if (Window.GetWindow(this) is { } owner)
        {
            picker.Owner = owner;
        }
        return picker.ShowDialog() == true ? picker.SelectedShortcut : null;
    }

    private async void OnAddCustomAppClick(object sender, RoutedEventArgs e)
    {
        if (_isLoadingAppsMenu || DataContext is not AppIntegrationViewModel vm || sender is not Button button)
            return;

        IReadOnlyList<InstalledApplication> installed;
        if (InstalledApplicationCatalog.TryGetCachedApplications(out var cached))
        {
            installed = cached;
        }
        else
        {
            _isLoadingAppsMenu = true;
            button.IsEnabled = false;
            try
            {
                installed = await Task.Run(() => InstalledApplicationCatalog.GetInstalledApplications());
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Failed to enumerate installed applications for custom app menu: {ex.Message}", "AppIntegrationPage");
                installed = [];
            }
            finally
            {
                button.IsEnabled = true;
                _isLoadingAppsMenu = false;
            }
        }

        if (!IsLoaded || !ReferenceEquals(DataContext, vm))
            return;

        var menu = new ContextMenu
        {
            MaxHeight = 420
        };

        var browseItem = new MenuItem
        {
            Header = AppLocalization.Get("AppInt_Custom_BrowseExe")
        };
        browseItem.Click += (_, _) => BrowseExecutableForCustomApp(vm);
        menu.Items.Add(browseItem);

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
                    Header = app.DisplayName.Replace("_", "__"),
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
        string? aumid = pfn != null ? TryResolvePackagedAumid(executablePath, pfn) : null;
        vm.AddCustomApp(processName, processName, executablePath, pfn, aumid);
    }

    private static string? TryResolvePackagedAumid(string executablePath, string pfn)
    {
        if (InstalledApplicationCatalog.TryGetCachedApplications(out var cached))
        {
            var match = cached.FirstOrDefault(app =>
                !string.IsNullOrEmpty(app.ApplicationUserModelId) &&
                (string.Equals(app.ExecutablePath, executablePath, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(app.PackageFamilyName, pfn, StringComparison.OrdinalIgnoreCase)));
            if (match != null)
                return match.ApplicationUserModelId;
        }

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    uint pid = (uint)process.Id;
                    if (string.Equals(ForegroundApplication.TryReadPackageFamilyName(pid), pfn, StringComparison.OrdinalIgnoreCase))
                    {
                        string? aumid = ForegroundApplication.TryReadApplicationUserModelId(pid);
                        if (!string.IsNullOrWhiteSpace(aumid))
                            return aumid;
                    }
                }
                catch
                {
                    // Ignore inaccessible processes.
                }
            }
        }

        return null;
    }

    private void OnDeleteCustomAppClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not AppIntegrationViewModel vm ||
            sender is not Button { Tag: AppIntegrationEntryViewModel item })
        {
            return;
        }

        if (ModalConfirmationDialog.ConfirmWarning(
                this,
                AppLocalization.Format("AppInt_Custom_DeleteConfirm_Message", item.DisplayName),
                AppLocalization.Get("AppInt_Custom_DeleteConfirm_Title")))
        {
            vm.RemoveIntegration(item);
        }
    }
}
