// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RemoteBuddy.App.Converters;
using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.App.Views;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;
using RemoteBuddy.Platform.Windows.Bluetooth;
using RemoteBuddy.Platform.Windows.Input;
using RemoteBuddy.Platform.Windows.Services;

namespace RemoteBuddy.App;

public partial class App : Application
{
    private const string MainInstanceMutexName = @"Local\RemoteBuddy.Windows.Main";
    private const string ShowWindowEventName = @"Local\RemoteBuddy.Windows.ShowWindow";
    private const string ExitRequestEventName = @"Local\RemoteBuddy.Windows.ExitRequest";

    private ConfigService? _configService;
    private MultiRemoteBluetoothManager? _bluetoothManager;
    private MainViewModel? _mainViewModel;
    private TrayMessageHost? _trayHost;
    private TrayMemoryManager? _memoryManager;
    private MainWindow? _mainWindow;
    private Mutex? _instanceMutex;
    private EventWaitHandle? _showWindowEvent;
    private RegisteredWaitHandle? _showWindowWait;
    private EventWaitHandle? _exitRequestEvent;
    private RegisteredWaitHandle? _exitRequestWait;
    private int _activeDialogCount;
    private bool _uiThemeApplied;
    private bool _isRestoringMainWindow;
    private volatile bool _isExplicitExit;
    private volatile bool _isSystemShutdown;
    private int _isShuttingDown;

    internal MainViewModel? MainViewModel => _mainViewModel;
    internal nint BackgroundHostHwnd => _trayHost?.Handle ?? 0;
    internal bool IsSystemShutdown => _isSystemShutdown;
    internal static string[] OriginalLaunchArgs { get; private set; } = [];

    private void OnStartup(object sender, StartupEventArgs e)
    {
        if (e.Args is ["--release-smoke-test"])
        {
            // Keep this resource-only check from creating a real user profile
            // when OnExit logs the normal application shutdown.
            AppLogger.Initialize(isEnabled: false);
            RunReleaseSmokeTest();
            return;
        }

        if (e.Args.FirstOrDefault(a => a.StartsWith(
                AppSelfUpdater.ApplyUpdateArgumentPrefix, StringComparison.OrdinalIgnoreCase)) is { } applyUpdateArg)
        {
            AppLogger.Initialize(isEnabled: false);
            AppSelfUpdater.ApplyUpdate(applyUpdateArg[AppSelfUpdater.ApplyUpdateArgumentPrefix.Length..]);
            Shutdown(0);
            return;
        }

        OriginalLaunchArgs = e.Args
            .Where(a => !string.Equals(a, BluetoothAdapterHelper.ElevationRelaunchArgument, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        bool noLogArg = e.Args.Any(a => string.Equals(a, "--no-log", StringComparison.OrdinalIgnoreCase));
        bool loggingEnabled = !noLogArg && ConfigService.ReadDiagnosticLoggingEnabled();
        bool isAdministrator = BluetoothAdapterHelper.IsAdministrator();
        AppLogger.Initialize(isEnabled: loggingEnabled);
        AppSelfUpdater.ConsumeUpdateResult();
        AppLogger.Info(
            $"=== Application Starting (PID: {Environment.ProcessId}, app_version={AboutViewModel.ResolveAppVersion()}, isAdmin={isAdministrator}, exe={Environment.ProcessPath ?? "unknown"}) ===",
            "App");
        AppLogger.Info($"OS: {Environment.OSVersion}, SystemUptimeSeconds: {Environment.TickCount64 / 1000}, .NET Runtime: {Environment.Version}", "App");

        bool elevationRelaunch = Array.Exists(e.Args, arg =>
            string.Equals(arg, BluetoothAdapterHelper.ElevationRelaunchArgument, StringComparison.OrdinalIgnoreCase));
        var instanceResult = SingleInstanceIpc.AcquireSingleInstance(
            MainInstanceMutexName,
            ExitRequestEventName,
            isAdministrator,
            elevationRelaunch);
        if (instanceResult.Outcome == SingleInstanceAcquisitionOutcome.AlreadyRunning)
        {
            AppLogger.Warn(
                isAdministrator
                    ? "Remote Buddy is already running in this Windows session and could not be replaced by elevated launch. Showing warning dialog."
                    : "Remote Buddy is already running in this Windows session; standard launch offering to activate existing window.",
                "App");
            AppLocalization.SetLanguage(ConfigService.ReadLanguageSetting());
            int exitCode = 1;
            if (!isAdministrator)
            {
                var promptResult = MessageBox.Show(
                    AppLocalization.Get("Startup_AlreadyRunning_Prompt"),
                    AppLocalization.Get("Startup_AlreadyRunning_Title"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);
                if (promptResult == MessageBoxResult.Yes)
                {
                    bool signaled = SingleInstanceIpc.TrySignalShowWindowEvent(ShowWindowEventName);
                    AppLogger.Info($"Duplicate standard launch requested activating existing window (signaled={signaled}).", "App");
                    if (signaled)
                    {
                        exitCode = 0;
                    }
                    else
                    {
                        MessageBox.Show(
                            AppLocalization.Get("Startup_AlreadyRunning_Message"),
                            AppLocalization.Get("Startup_AlreadyRunning_Title"),
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                }
            }
            else
            {
                MessageBox.Show(
                    AppLocalization.Get("Startup_AlreadyRunning_Message"),
                    AppLocalization.Get("Startup_AlreadyRunning_Title"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            Shutdown(exitCode);
            return;
        }
        _instanceMutex = instanceResult.Mutex;
        if (instanceResult.ReplacedExisting)
        {
            AppLogger.Info("Elevated launch replaced an existing Remote Buddy instance in this Windows session.", "App");
        }

        // Administrator privileges are checked in the Permissions & Drivers tab
        // after startup; launching as a standard user must not show a modal dialog.
        if (!isAdministrator)
            AppLogger.Warn("Remote Buddy launched without administrator privileges; admin status is available in the Permissions & Drivers tab.", "App");

        // Global unhandled exception handlers for diagnostic logging
        AppDomain.CurrentDomain.UnhandledException += (s, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                AppLogger.Error("AppDomain UnhandledException", ex, "App");
            }
            else
            {
                AppLogger.Error($"AppDomain UnhandledException object: {args.ExceptionObject}", component: "App");
            }
            ReleaseKeysOnCrash();
        };

        DispatcherUnhandledException += (s, args) =>
        {
            AppLogger.Error("DispatcherUnhandledException encountered", args.Exception, "App");
            ReleaseKeysOnCrash();
        };

        TaskScheduler.UnobservedTaskException += (s, args) =>
        {
            AppLogger.Error("TaskScheduler UnobservedTaskException", args.Exception, "App");
            args.SetObserved();
        };

        bool startMinimized = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));

        // Keep the background host alive when MainWindow is destroyed on minimize-to-tray
        // or when modal dialogs close.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        SessionEnding += OnSessionEnding;

        RemoteBuddy.Platform.Windows.Audio.VirtualAudioAuditor.PrewarmEndpointCache();
        _configService = new ConfigService();
        AppLocalization.SetLanguage(_configService.Current.Language);
        StartupService.TryUpgradeStartupToElevatedIfNeeded();
        _bluetoothManager = new MultiRemoteBluetoothManager(() => _configService.Read(c => c.VoiceAutoStopMinutes));
        _mainViewModel = new MainViewModel(
            _configService,
            _bluetoothManager,
            executeMapping: null,
            applyUpdate: new AppSelfUpdater(ExitApplication, launchArgs: OriginalLaunchArgs).DownloadAndRestartAsync);
        _mainViewModel.GeneralVm.ColorModeChanged += RefreshColorModeIfApplied;

        _memoryManager = new TrayMemoryManager(
            canTrimNow: CanTrimBackgroundMemory,
            releaseUiCaches: ReleaseBackgroundUiCaches,
            dispatcher: Dispatcher,
            canReleaseCaches: CanReleaseBackgroundUiCaches,
            keepRetryingAfterBackoff: true);

        // Create a lightweight hidden Win32 window for tray notifications, RawInput,
        // clipboard ownership, and OS broadcasts without instantiating WPF MainWindow.
        _trayHost = new TrayMessageHost(
            _mainViewModel,
            Dispatcher,
            onShowMainWindow: ShowOrRestoreMainWindow,
            onExitRequested: ExitApplication,
            onSystemSettingsChanged: OnSystemSettingsChanged,
            onSystemShutdownDetected: () =>
            {
                _isSystemShutdown = true;
                _memoryManager?.CancelPendingTrim();
            },
            onSystemShutdownConfirmed: () =>
            {
                _isSystemShutdown = true;
                ExitApplication();
            },
            ensureUiThemeApplied: EnsureUiThemeApplied,
            onTransientWindowClosed: ScheduleTransientMemoryTrimIfIdle);

        try
        {
            _showWindowEvent = SingleInstanceIpc.CreateShowWindowEvent(ShowWindowEventName);
            _showWindowWait = ThreadPool.RegisterWaitForSingleObject(
                _showWindowEvent,
                (_, timedOut) =>
                {
                    if (timedOut) return;
                    try
                    {
                        Dispatcher.BeginInvoke(() =>
                        {
                            if (Windows.OfType<OnboardingWindow>().FirstOrDefault(w => w.IsVisible) is { } wizard)
                            {
                                if (wizard.WindowState == WindowState.Minimized) wizard.WindowState = WindowState.Normal;
                                wizard.Activate();
                                return;
                            }
                            if (_configService?.Current.NeedsInitialOnboarding == false)
                            {
                                ShowOrRestoreMainWindow();
                            }
                        });
                    }
                    catch { }
                },
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to register single-instance activation wait handle: {ex.Message}", "App");
        }

        try
        {
            _exitRequestEvent = SingleInstanceIpc.CreateExitRequestEvent(ExitRequestEventName);
            _exitRequestWait = ThreadPool.RegisterWaitForSingleObject(
                _exitRequestEvent,
                (_, timedOut) =>
                {
                    if (timedOut) return;
                    AppLogger.Info("Received elevated replacement exit signal; shutting down current instance.", "App");
                    ExitApplication();
                },
                null,
                Timeout.Infinite,
                executeOnlyOnce: true);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to register single-instance exit wait handle: {ex.Message}", "App");
        }

        _mainViewModel.RequestOpenWizard += mode => ShowWizardWindow(mode);
        _mainViewModel.RequestOpenWizardWithMode += (mode, voiceModeIndex) => ShowWizardWindow(mode, voiceModeIndex);
        _mainViewModel.RequestOpenNewRemoteProbe += owner => ShowNewRemoteProbeWindow(owner as Window);
        _mainViewModel.RefreshInputSources();

        OnboardingElevationDraft? draft = null;
        if (elevationRelaunch && isAdministrator)
        {
            string prefix = BluetoothAdapterHelper.OnboardingResumeArgumentPrefix;
            string? resume = e.Args.FirstOrDefault(arg => arg.StartsWith(prefix, StringComparison.Ordinal));
            if (resume != null && Guid.TryParseExact(resume[prefix.Length..], "N", out Guid resumeId))
                draft = OnboardingElevationDraft.Consume(_configService.ConfigFilePath, resumeId);
        }

        bool showedInitialSetup = _configService.Current.NeedsInitialOnboarding;
        var startupWizardMode = GetStartupWizardMode(showedInitialSetup, draft?.Mode);
        if (showedInitialSetup)
        {
            AppLogger.Info("First-time setup detected: opening Onboarding wizard", "App");
            ShowWizardWindow(WizardMode.Full, null, draft is { Mode: WizardMode.Full } ? draft : null);
            if (Volatile.Read(ref _isShuttingDown) != 0) return;
            if (_configService.Current.NeedsInitialOnboarding)
            {
                AppLogger.Info("First-time setup was not completed, shutting down application.", "App");
                ExitApplication();
                return;
            }
        }

        if (Volatile.Read(ref _isShuttingDown) != 0) return;

        var savedDevices = _configService.Current.Devices
            .Where(d => d.BluetoothAddress != 0)
            .DistinctBy(d => d.BluetoothAddress)
            .ToArray();
        _bluetoothManager.SetAutoReconnectTargets(savedDevices.Select(d => d.BluetoothAddress));
        foreach (var device in savedDevices)
        {
            _bluetoothManager.SetDeviceVoiceSettings(device);
            if (!_bluetoothManager.IsDeviceReady(device.BluetoothAddress))
            {
                _ = _bluetoothManager.ConnectAsync(device.BluetoothAddress);
            }
        }

        if (!showedInitialSetup && startupWizardMode is { } resumedMode)
        {
            ShowWizardWindow(resumedMode, null, draft);
            if (Volatile.Read(ref _isShuttingDown) != 0) return;
        }

        bool shouldShowMainWindow = !startMinimized || (showedInitialSetup && _configService.Current.HasSkippedOnboarding);
        if (shouldShowMainWindow)
        {
            ShowOrRestoreMainWindow();
        }
        else
        {
            _memoryManager.ScheduleTrim(TrayMemoryManager.MinimizedStartupTrimDelay);
        }

        _mainViewModel.ShowVoiceShortcutStartupNotice();
        _mainViewModel.PrepareStartupVoiceToolIfNeeded();
        _ = _mainViewModel.AboutVm.CheckForUpdateReminderAsync();
        AppLogger.Info("Application startup sequence completed successfully", "App");
    }

    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        AppLogger.Info($"Windows session ending (reason={e.ReasonSessionEnding})", "App");
        _isSystemShutdown = true;
        _memoryManager?.CancelPendingTrim();
    }

    internal void ShowOrRestoreMainWindow()
    {
        if (Volatile.Read(ref _isShuttingDown) != 0 || _mainViewModel == null) return;

        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
            {
                Dispatcher.BeginInvoke(ShowOrRestoreMainWindow);
            }
            return;
        }

        if (_configService?.Current.NeedsInitialOnboarding == true)
        {
            if (Windows.OfType<OnboardingWindow>().FirstOrDefault(w => w.IsVisible) is { } wizard)
            {
                if (wizard.WindowState == WindowState.Minimized) wizard.WindowState = WindowState.Normal;
                wizard.Activate();
            }
            return;
        }

        // Intentionally drop (rather than queue) re-entrant restore requests while a restore is
        // already in flight: the active call will finish showing and activating MainWindow.
        if (_isRestoringMainWindow) return;
        _isRestoringMainWindow = true;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            _memoryManager?.CancelPendingTrim();
            EnsureUiThemeApplied();

            if (_mainWindow == null)
            {
                var window = new MainWindow { DataContext = _mainViewModel };
                Volatile.Write(ref _mainWindow, window);
                MainWindow = window;
                _mainViewModel.IsMainWindowOpen = true;
                window.Closed += OnMainWindowClosed;
            }

            _mainWindow.RestoreWindow();
            AppLogger.Info($"Restored main window (page={_mainViewModel.ActivePageName}, elapsedMs={sw.ElapsedMilliseconds})", "App");
        }
        finally
        {
            _isRestoringMainWindow = false;
        }
    }

    private void OnMainWindowClosed(object? sender, EventArgs e)
    {
        if (sender is not MainWindow window) return;
        window.Closed -= OnMainWindowClosed;

        if (ReferenceEquals(_mainWindow, window))
        {
            Volatile.Write(ref _mainWindow, null);
            if (ReferenceEquals(MainWindow, window))
            {
                MainWindow = null;
            }
            if (_mainViewModel != null)
            {
                _mainViewModel.IsMainWindowOpen = false;
            }
        }

        if (window.ShouldExitOnClose || _isExplicitExit || _isSystemShutdown)
        {
            ExitApplication();
        }
        else
        {
            _memoryManager?.ScheduleTrim(TrayMemoryManager.WindowClosedTrimDelay);
        }
    }

    internal void ExitApplication()
    {
        if (Interlocked.Exchange(ref _isShuttingDown, 1) != 0) return;
        _isExplicitExit = true;
        _memoryManager?.CancelPendingTrim();

        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
            {
                Dispatcher.BeginInvoke(CompleteShutdownOnUi);
            }
            return;
        }

        CompleteShutdownOnUi();
    }

    private void CompleteShutdownOnUi()
    {
        _mainViewModel?.CommonPhraseInserterForTest.RestorePendingClipboard();

        if (_mainWindow is { } mw)
        {
            mw.IsExplicitExit = true;
            try { mw.Close(); } catch { }
        }

        if (!Dispatcher.HasShutdownStarted)
        {
            Shutdown();
        }
    }

    private bool CanReleaseBackgroundUiCaches() =>
        !_isExplicitExit &&
        Volatile.Read(ref _isShuttingDown) == 0 &&
        !_isSystemShutdown &&
        Volatile.Read(ref _mainWindow) == null &&
        Volatile.Read(ref _activeDialogCount) == 0 &&
        _trayHost is { HasTransientWindowsOpen: false };

    private bool CanTrimBackgroundMemory() =>
        CanReleaseBackgroundUiCaches() &&
        _mainViewModel is { IsVoiceActive: false };

    private void ReleaseBackgroundUiCaches()
    {
        _mainViewModel?.MappingVm.ReleaseUiCaches();
    }

    private void ScheduleTransientMemoryTrimIfIdle()
    {
        if (Volatile.Read(ref _isShuttingDown) == 0 && Volatile.Read(ref _mainWindow) == null && Volatile.Read(ref _activeDialogCount) == 0)
        {
            _memoryManager?.ScheduleTrim(TrayMemoryManager.TransientWindowClosedTrimDelay);
        }
    }

    internal void EnsureUiThemeApplied()
    {
        if (_uiThemeApplied || _configService == null) return;
        _uiThemeApplied = true;
        RemoteBuddy.App.Resources.UiTheme.Apply(this, _configService.Current.ColorMode);
    }

    internal static WizardMode? GetStartupWizardMode(bool needsInitialSetup, WizardMode? draftMode) =>
        needsInitialSetup ? WizardMode.Full :
        draftMode is WizardMode.Full or WizardMode.DeviceOnly or WizardMode.Integration ? draftMode : null;

    private void ShowWizardWindow(WizardMode mode, int? voiceModeIndex = null, OnboardingElevationDraft? draft = null)
    {
        if (Volatile.Read(ref _isShuttingDown) != 0 || _configService == null || _bluetoothManager == null || _mainViewModel == null) return;

        AppLogger.Info($"Showing wizard dialog window: Mode={mode}", "App");
        _memoryManager?.CancelPendingTrim();
        EnsureUiThemeApplied();
        Interlocked.Increment(ref _activeDialogCount);

        var onboardingVm = new OnboardingViewModel(_configService, _bluetoothManager, mode, voiceModeIndex ?? draft?.VoiceModeIndex);
        _mainViewModel.ActiveOnboardingVm = onboardingVm;
        if (draft != null) onboardingVm.ResumeAfterElevation(draft);

        var onboardingWin = new OnboardingWindow { DataContext = onboardingVm };
        if (_mainWindow is { IsVisible: true } activeMain)
        {
            onboardingWin.Owner = activeMain;
        }

        onboardingVm.RequestClose += () => onboardingWin.Close();
        try
        {
            onboardingWin.ShowDialog();
            AppLogger.Info($"Wizard dialog closed. Mode={mode}, HasCompletedOnboarding={_configService.Current.HasCompletedOnboarding}", "App");
        }
        finally
        {
            Interlocked.Decrement(ref _activeDialogCount);
            onboardingVm.Dispose();
            _mainViewModel.ActiveOnboardingVm = null;
            _bluetoothManager.SetAutoReconnectTargets(_configService.Current.Devices.Select(d => d.BluetoothAddress));
            _mainViewModel.DevicesVm.Reload();
            _mainViewModel.IntegrationsVm.Reload();
            _mainViewModel.MappingVm.LoadMappings();
            _mainViewModel.GeneralVm.RefreshState();
            _mainViewModel.RefreshConnectedDeviceName();
            ScheduleTransientMemoryTrimIfIdle();
        }
    }

    internal void ShowNewRemoteProbeWindow(Window? owner = null)
    {
        if (_mainViewModel == null) return;
        if (Windows.OfType<NewRemoteProbeWindow>().Any(w => w.IsVisible)) return;

        AppLogger.Info("Opening Detect New Remote probe wizard", "App");
        _memoryManager?.CancelPendingTrim();
        EnsureUiThemeApplied();
        Interlocked.Increment(ref _activeDialogCount);
        try
        {
            RunWithProbeSuspension(
                _mainViewModel,
                runProbe: () =>
                {
                    WindowsNewRemoteProbeBackend? backend = null;
                    NewRemoteProbeViewModel? probeVm = null;
                    try
                    {
                        backend = new WindowsNewRemoteProbeBackend();
                        probeVm = new NewRemoteProbeViewModel(
                            backend,
                            AboutViewModel.ResolveAppVersion(),
                            RuntimeInformation.ProcessArchitecture switch
                            {
                                Architecture.Arm64 => "arm64",
                                Architecture.X64 => "x64",
                                _ => "x86"
                            });
                        backend = null;

                        var probeWin = new NewRemoteProbeWindow { DataContext = probeVm };
                        var effectiveOwner = owner ?? (_mainWindow is { IsVisible: true } ? _mainWindow : null);
                        if (effectiveOwner != null)
                        {
                            probeWin.Owner = effectiveOwner;
                        }

                        probeVm.RequestClose += () => probeWin.Close();
                        probeWin.ShowDialog();
                    }
                    finally
                    {
                        probeVm?.StopAll();
                        probeVm?.Dispose();
                        backend?.Dispose();
                    }
                },
                resolveRestoreHwnd: () =>
                {
                    nint restoreHwnd = 0;
                    if (owner is OnboardingWindow { IsLoaded: true })
                    {
                        restoreHwnd = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
                    }
                    if (restoreHwnd == 0)
                    {
                        restoreHwnd = BackgroundHostHwnd;
                    }
                    return restoreHwnd;
                });
        }
        finally
        {
            Interlocked.Decrement(ref _activeDialogCount);
            ScheduleTransientMemoryTrimIfIdle();
        }
    }

    internal static void RunWithProbeSuspension(
        MainViewModel mainViewModel,
        Action runProbe,
        Func<nint> resolveRestoreHwnd)
    {
        bool alreadySuspended = mainViewModel.IsNewRemoteProbeActive;
        bool didSuspend = false;
        try
        {
            if (!alreadySuspended)
            {
                didSuspend = true;
                mainViewModel.SuspendForNewRemoteProbe();
            }

            runProbe();
        }
        finally
        {
            if (didSuspend && mainViewModel.IsNewRemoteProbeActive)
            {
                nint restoreHwnd = 0;
                try { restoreHwnd = resolveRestoreHwnd(); } catch { }
                mainViewModel.ResumeAfterNewRemoteProbe(restoreHwnd);
            }
        }
    }

    private void ReleaseKeysOnCrash()
    {
        try { NativeInputSender.ReleaseAllHeldSyntheticKeys(); } catch { }
        try { _mainViewModel?.ReleaseVoiceKeysOnCrash(); } catch { }
    }

    internal void OnSystemColorModeChanged()
    {
        if (_configService?.Current.ColorMode == RemoteBuddy.Core.Models.ColorMode.System)
            RefreshColorModeIfApplied();
    }

    internal void OnSystemSettingsChanged()
    {
        OnSystemColorModeChanged();
        AppLocalization.RefreshSystemLanguage();
    }

    private void RefreshColorModeIfApplied()
    {
        if (_uiThemeApplied && _configService != null)
        {
            RemoteBuddy.App.Resources.UiTheme.Apply(this, _configService.Current.ColorMode);
        }
    }

    private void RunReleaseSmokeTest()
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        AppLocalization.SetLanguage(AppLocalization.SystemCode);
        RemoteBuddy.App.Resources.UiTheme.Apply(this, RemoteBuddy.Core.Models.ColorMode.System);

        // Verify reflection-based JSON serialization, Task Scheduler dynamic COM interop,
        // WinRT activation, WASAPI audio audit, update signing crypto, and all packaged PNG
        // resources survive partial IL trimming in self-contained publishes.
        var roundTrippedConfig = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(new AppConfig()));
        if (roundTrippedConfig is null)
            throw new InvalidOperationException("AppConfig JSON round-trip returned null.");

        StartupService.VerifyTaskSchedulerComInterop();

        if (string.IsNullOrEmpty(global::Windows.Devices.Bluetooth.BluetoothLEDevice.GetDeviceSelector()))
            throw new InvalidOperationException("WinRT BluetoothLEDevice.GetDeviceSelector() returned empty.");
        _ = new global::Windows.Management.Deployment.PackageManager();

        _ = RemoteBuddy.Platform.Windows.Audio.VirtualAudioAuditor.AuditCableInputDevice(forceRefresh: true);

        byte[] payload = UpdateSignatureVerifier.BuildCanonicalPayload(
            UpdateSignatureVerifier.DefaultKeyId,
            "v26-01-01.1",
            "Remote_Buddy_Windows_v26-01-01.1_x64.zip",
            1,
            new string('0', 64),
            new Dictionary<string, string>
            {
                [UpdatePackageApplier.ExeFileName] = new string('1', 64),
                [FridaGadgetAssets.DllFileName] = new string('2', 64)
            });
        if (payload.Length == 0)
            throw new InvalidOperationException("UpdateSignatureVerifier canonical payload was empty.");

        var illustrationConverter = new RemoteIllustrationConverter();
        foreach (string resourcePath in RemoteCatalog.All.Select(r => r.IllustrationResourcePath).Distinct())
        {
            if (illustrationConverter.Convert(resourcePath, typeof(ImageSource), null, CultureInfo.InvariantCulture)
                is not BitmapSource bitmap || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
            {
                throw new InvalidOperationException($"Failed to decode remote illustration resource: {resourcePath}");
            }
        }

        foreach (string assetPath in new[] { "/Resources/app.png", "/Resources/WeChatSponsorQR.png", "/Resources/AlipaySponsorQR.png" })
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri("pack://application:,,,/RemoteBuddy.App;component" + assetPath);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            if (bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
                throw new InvalidOperationException($"Failed to decode packaged PNG resource: {assetPath}");
        }

        // Load the packaged WPF resources and lay out the main window without starting
        // the tray, Bluetooth, or the user's singleton instance.
        var window = new MainWindow();
        window.ApplyTemplate();
        var size = new Size(1200, 800);
        window.Measure(size);
        window.Arrange(new Rect(size));
        window.Close();
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppLogger.Info($"=== Application Exiting (ExitCode: {e.ApplicationExitCode}) ===", "App");
        SessionEnding -= OnSessionEnding;
        _memoryManager?.Dispose();
        _memoryManager = null;
        _showWindowWait?.Unregister(null);
        _showWindowWait = null;
        _showWindowEvent?.Dispose();
        _showWindowEvent = null;
        _exitRequestWait?.Unregister(null);
        _exitRequestWait = null;
        _exitRequestEvent?.Dispose();
        _exitRequestEvent = null;
        if (_mainViewModel != null)
        {
            _mainViewModel.GeneralVm.ColorModeChanged -= RefreshColorModeIfApplied;
        }
        _trayHost?.Dispose();
        _trayHost = null;
        _mainViewModel?.Dispose();
        _bluetoothManager?.Dispose();
        RemoteBuddy.Platform.Windows.Audio.VirtualAudioAuditor.Shutdown();
        try { _instanceMutex?.ReleaseMutex(); } catch { }
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }

}
