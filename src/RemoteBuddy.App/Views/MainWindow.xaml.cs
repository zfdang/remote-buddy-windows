// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.App.Views.Pages;
using RemoteBuddy.Core.Diagnostics;

namespace RemoteBuddy.App.Views;

public partial class MainWindow : Window
{
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private MainViewModel? _subscribedViewModel;
    private DevicesPage? _devicesPage;
    private MappingPage? _mappingPage;

    public bool IsExplicitExit { get; set; } = false;
    internal bool ShouldExitOnClose { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Activated += OnWindowActivatedChanged;
        Deactivated += OnWindowActivatedChanged;
        IsVisibleChanged += OnWindowVisibilityChanged;
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;
    }

    public void RestoreWindow()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Activate();
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            SetForegroundWindow(hwnd);
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;

        bool isSystemShutdown = (Application.Current as App)?.IsSystemShutdown == true;
        if (!isSystemShutdown && !vm.MappingVm.MayLeaveForm())
        {
            e.Cancel = true;
            return;
        }
        vm.MappingVm.CloseEditor();
        if (!IsExplicitExit && !isSystemShutdown && vm.GeneralVm.MinimizeToTrayOnClose)
        {
            // Close and destroy the WPF window instead of calling Hide() so its visual tree,
            // pages, bitmaps, and DirectX/MIL render surfaces are released while in the tray.
            ShouldExitOnClose = false;
            return;
        }

        ShouldExitOnClose = true;
        vm.CommonPhraseInserterForTest.RestorePendingClipboard();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        Loaded -= OnLoaded;
        Activated -= OnWindowActivatedChanged;
        Deactivated -= OnWindowActivatedChanged;
        IsVisibleChanged -= OnWindowVisibilityChanged;
        Closing -= OnWindowClosing;
        Closed -= OnWindowClosed;

        if (PageContentContainer.Content is FrameworkElement activePage)
        {
            activePage.DataContext = null;
        }
        PageContentContainer.Content = null;
        if (_devicesPage != null) _devicesPage.DataContext = null;
        _devicesPage = null;
        if (_mappingPage != null) _mappingPage.DataContext = null;
        _mappingPage = null;

        if (_subscribedViewModel != null)
        {
            _subscribedViewModel.IsMainWindowActive = false;
            _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedViewModel = null;
        }
        else if (DataContext is MainViewModel vm)
        {
            vm.IsMainWindowActive = false;
        }

        DataContext = null;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            if (!ReferenceEquals(_subscribedViewModel, vm))
            {
                if (_subscribedViewModel != null)
                {
                    _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
                }
                _subscribedViewModel = vm;
                _subscribedViewModel.PropertyChanged += OnViewModelPropertyChanged;
            }
            SwitchPage(vm.ActivePageName);
            UpdateWindowActiveState();
        }
    }

    private void OnWindowActivatedChanged(object? sender, EventArgs e)
    {
        UpdateWindowActiveState();
    }

    private void OnWindowVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        UpdateWindowActiveState();
    }

    private void UpdateWindowActiveState()
    {
        if (DataContext is MainViewModel vm)
        {
            vm.IsMainWindowActive = IsVisible && IsActive;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ActivePageName) && sender is MainViewModel vm)
        {
            SwitchPage(vm.ActivePageName);
        }
    }

    private void SwitchPage(string pageName)
    {
        if (DataContext is not MainViewModel vm) return;

        var elapsed = Stopwatch.StartNew();
        bool isDevicesPage = pageName is "Devices" or "Connection";
        bool isMappingPage = pageName == "Mapping";
        UserControl nextPage = isDevicesPage
            ? _devicesPage ??= new DevicesPage { DataContext = vm.DevicesVm }
            : isMappingPage
                ? _mappingPage ??= new MappingPage { DataContext = vm.MappingVm }
                : CreatePage(pageName, vm);
        if (isDevicesPage && !ReferenceEquals(nextPage.DataContext, vm.DevicesVm))
            nextPage.DataContext = vm.DevicesVm;
        if (isMappingPage && !ReferenceEquals(nextPage.DataContext, vm.MappingVm))
            nextPage.DataContext = vm.MappingVm;
        if (ReferenceEquals(PageContentContainer.Content, nextPage)) return;

        if (PageContentContainer.Content is FrameworkElement previousPage &&
            !ReferenceEquals(previousPage, _devicesPage) &&
            !ReferenceEquals(previousPage, _mappingPage))
        {
            previousPage.DataContext = null;
        }
        PageContentContainer.Content = nextPage;
        long setupMs = elapsed.ElapsedMilliseconds;
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            if (ReferenceEquals(PageContentContainer.Content, nextPage) && elapsed.ElapsedMilliseconds >= 100)
                AppLogger.Info($"Page navigation: page={pageName}, setupMs={setupMs}, idleMs={elapsed.ElapsedMilliseconds}", "Navigation");
        }));
    }

    internal static UserControl CreatePage(string pageName, MainViewModel vm) => pageName switch
    {
        "General" => new GeneralPage { DataContext = vm.GeneralVm },
        "Permissions" or "Environment" => new EnvironmentPage { DataContext = vm.EnvironmentVm },
        "Devices" or "Connection" => new DevicesPage { DataContext = vm.DevicesVm },
        "Integrations" => new IntegrationsPage { DataContext = vm.IntegrationsVm },
        "Mapping" => new MappingPage { DataContext = vm.MappingVm },
        "CommonPhrases" => new CommonPhrasesPage { DataContext = vm.CommonPhrasesVm },
        "AppIntegration" => new AppIntegrationPage { DataContext = vm.AppIntegrationVm },
        "About" => new AboutPage { DataContext = vm.AboutVm },
        "Settings" => new SettingsPage { DataContext = vm.SettingsVm },
        _ => new GeneralPage { DataContext = vm.GeneralVm }
    };
}
