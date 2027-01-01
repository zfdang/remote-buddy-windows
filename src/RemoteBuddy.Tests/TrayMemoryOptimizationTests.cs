// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.App.Views;
using RemoteBuddy.App.Views.Controls;
using RemoteBuddy.App.Views.Pages;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public class TrayMemoryOptimizationTests
{
    private sealed class AudioLevelStubBluetoothManager : IBluetoothManager
    {
        public bool IsScanning => false;
        public bool IsConnected => false;
        public bool IsReady => false;
        public bool IsStreaming => false;
        public float CurrentGain { get; set; } = 1.0f;
        public BluetoothSessionState SessionState => BluetoothSessionState.Idle;
        public string ConnectedDeviceName => string.Empty;
        public ulong ConnectedDeviceAddress => 0;
        public Guid? ConnectedDeviceContainerId => null;
        public RemoteDeviceInformation? ConnectedDeviceInformation => null;
        public G9N9NVoiceButtonMode VoiceButtonMode { get; set; } = G9N9NVoiceButtonMode.HoldToTalk;

        public event Action<RemoteDevice>? DeviceDiscovered { add { } remove { } }
        public event Action<ulong, bool, string>? ConnectionStatusChanged { add { } remove { } }
        public event Action<ulong>? ConnectedDeviceInformationChanged { add { } remove { } }
        public event Action<ulong, float>? AudioLevelChanged;
        public event Action<ulong>? VoiceButtonPressed { add { } remove { } }
        public event Action<ulong>? VoiceSessionStarted { add { } remove { } }
        public event Action<ulong>? VoiceSessionEnded { add { } remove { } }

        public void RaiseAudioLevel(float level, ulong address = 0) => AudioLevelChanged?.Invoke(address, level);
        public void StartScanning() { }
        public void StopScanning() { }
        public Task DiscoverPairedRemotesAsync() => Task.CompletedTask;
        public void StartScan() { }
        public void StopScan() { }
        public Task<bool> ConnectAsync(ulong bluetoothAddress) => Task.FromResult(false);
        public void Disconnect() { }
        public Task<bool> StartVoiceSessionAsync() => Task.FromResult(false);
        public Task<bool> StopVoiceSessionAsync() => Task.FromResult(false);
        public void Dispose() { }
    }

    private static string CreateTempConfigPath()
    {
        string dir = Path.Combine(Path.GetTempPath(), "RemoteBuddy_TrayMemTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "config.json");
    }

    [Fact]
    public void TrayMemoryManager_DebouncesMultipleSchedulesIntoSingleTrim()
    {
        int releaseCount = 0;
        int trimCount = 0;
        using var trimmed = new ManualResetEventSlim(false);
        using var manager = new TrayMemoryManager(
            canTrimNow: () => true,
            releaseUiCaches: () => Interlocked.Increment(ref releaseCount),
            compactAndTrim: () =>
            {
                Interlocked.Increment(ref trimCount);
                trimmed.Set();
            });

        manager.ScheduleTrim(TimeSpan.FromMilliseconds(120));
        manager.ScheduleTrim(TimeSpan.FromMilliseconds(80));
        manager.ScheduleTrim(TimeSpan.FromMilliseconds(60));

        Assert.True(trimmed.Wait(TimeSpan.FromSeconds(3)), "Expected debounced trim to execute.");
        Thread.Sleep(150);

        Assert.Equal(1, Volatile.Read(ref releaseCount));
        Assert.Equal(1, Volatile.Read(ref trimCount));
    }

    [Fact]
    public void TrayMemoryManager_CancelPendingTrimPreventsExecution()
    {
        int trimCount = 0;
        using var manager = new TrayMemoryManager(
            canTrimNow: () => true,
            releaseUiCaches: () => { },
            compactAndTrim: () => Interlocked.Increment(ref trimCount));

        manager.ScheduleTrim(TimeSpan.FromMilliseconds(80));
        manager.CancelPendingTrim();
        Thread.Sleep(200);

        Assert.Equal(0, Volatile.Read(ref trimCount));
    }

    [Fact]
    public void TrayMemoryManager_SkipsTrimWhenNotIdle()
    {
        int releaseCount = 0;
        int trimCount = 0;
        bool isIdle = false;
        using var trimmed = new ManualResetEventSlim(false);
        using var manager = new TrayMemoryManager(
            canTrimNow: () => Volatile.Read(ref isIdle),
            releaseUiCaches: () => Interlocked.Increment(ref releaseCount),
            compactAndTrim: () =>
            {
                Interlocked.Increment(ref trimCount);
                trimmed.Set();
            });

        manager.ScheduleTrim(TimeSpan.FromMilliseconds(40));
        Thread.Sleep(150);
        Assert.Equal(0, Volatile.Read(ref releaseCount));
        Assert.Equal(0, Volatile.Read(ref trimCount));

        Volatile.Write(ref isIdle, true);
        manager.ScheduleTrim(TimeSpan.FromMilliseconds(40));
        Assert.True(trimmed.Wait(TimeSpan.FromSeconds(3)));
        Assert.Equal(1, Volatile.Read(ref releaseCount));
        Assert.Equal(1, Volatile.Read(ref trimCount));
    }

    [Fact]
    public void TrayMemoryManager_WithDispatcher_ReleasesCachesOnUiThreadAndTrimsOffUiThread()
    {
        Exception? threadEx = null;
        int uiThreadId = 0;
        int releaseThreadId = 0;
        int trimThreadId = 0;
        using var trimmed = new ManualResetEventSlim(false);

        var thread = new Thread(() =>
        {
            try
            {
                uiThreadId = Environment.CurrentManagedThreadId;
                var dispatcher = Dispatcher.CurrentDispatcher;
                using var manager = new TrayMemoryManager(
                    canTrimNow: () => true,
                    releaseUiCaches: () => Volatile.Write(ref releaseThreadId, Environment.CurrentManagedThreadId),
                    compactAndTrim: () =>
                    {
                        Volatile.Write(ref trimThreadId, Environment.CurrentManagedThreadId);
                        trimmed.Set();
                        dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    },
                    dispatcher: dispatcher);

                manager.ScheduleTrim(TimeSpan.FromMilliseconds(30));

                // Safety shutdown timer so the test can never hang on failure.
                var watchdog = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Normal, (_, _) =>
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
                }, dispatcher);
                watchdog.Start();

                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadEx != null) throw threadEx;
        Assert.True(trimmed.IsSet, "Expected non-blocking Dispatcher trim to complete.");
        Assert.Equal(uiThreadId, Volatile.Read(ref releaseThreadId));
        Assert.NotEqual(0, Volatile.Read(ref trimThreadId));
        Assert.NotEqual(uiThreadId, Volatile.Read(ref trimThreadId));
    }

    [Fact]
    public void TrayMemoryManager_DefaultsUse15sStartupDelayAndExpectedBackoffSchedule()
    {
        Assert.Equal(TimeSpan.FromSeconds(15), TrayMemoryManager.MinimizedStartupTrimDelay);
        Assert.Equal(
            [
                TimeSpan.FromSeconds(5),
                TimeSpan.FromSeconds(15),
                TimeSpan.FromSeconds(30),
                TimeSpan.FromSeconds(60)
            ],
            TrayMemoryManager.DefaultRetryBackoffDelays);
    }

    [Fact]
    public void TrayMemoryManager_RetriesWithBackoffUntilIdleThenTrimsOnce()
    {
        int checkCount = 0;
        int releaseCount = 0;
        int trimCount = 0;
        using var trimmed = new ManualResetEventSlim(false);
        using var manager = new TrayMemoryManager(
            canTrimNow: () => Interlocked.Increment(ref checkCount) >= 3,
            releaseUiCaches: () => Interlocked.Increment(ref releaseCount),
            compactAndTrim: () =>
            {
                Interlocked.Increment(ref trimCount);
                trimmed.Set();
            },
            retryDelays:
            [
                TimeSpan.FromMilliseconds(30),
                TimeSpan.FromMilliseconds(60),
                TimeSpan.FromMilliseconds(120),
                TimeSpan.FromMilliseconds(240)
            ]);

        manager.ScheduleTrim(TimeSpan.FromMilliseconds(20));

        Assert.True(trimmed.Wait(TimeSpan.FromSeconds(3)), "Expected backoff retry to execute trim once idle.");
        Thread.Sleep(150);

        Assert.Equal(1, Volatile.Read(ref trimCount));
        Assert.Equal(1, Volatile.Read(ref releaseCount));
        Assert.Equal(4, Volatile.Read(ref checkCount));
    }

    [Fact]
    public void TrayMemoryManager_StopsRetryingAfterConfiguredRetryLimit()
    {
        int checkCount = 0;
        int releaseCount = 0;
        int trimCount = 0;
        using var exhausted = new ManualResetEventSlim(false);
        using var manager = new TrayMemoryManager(
            canTrimNow: () =>
            {
                if (Interlocked.Increment(ref checkCount) == 5)
                {
                    exhausted.Set();
                }
                return false;
            },
            releaseUiCaches: () => Interlocked.Increment(ref releaseCount),
            compactAndTrim: () => Interlocked.Increment(ref trimCount),
            retryDelays:
            [
                TimeSpan.FromMilliseconds(20),
                TimeSpan.FromMilliseconds(30),
                TimeSpan.FromMilliseconds(40),
                TimeSpan.FromMilliseconds(50)
            ]);

        manager.ScheduleTrim(TimeSpan.FromMilliseconds(20));

        Assert.True(exhausted.Wait(TimeSpan.FromSeconds(3)), "Expected initial attempt plus 4 retries.");
        Thread.Sleep(200);

        Assert.Equal(5, Volatile.Read(ref checkCount));
        Assert.Equal(0, Volatile.Read(ref releaseCount));
        Assert.Equal(0, Volatile.Read(ref trimCount));
    }

    [Fact]
    public void TrayMemoryManager_CancelPendingTrimStopsBackoffRetries()
    {
        int checkCount = 0;
        int trimCount = 0;
        using var firstCheck = new ManualResetEventSlim(false);
        using var manager = new TrayMemoryManager(
            canTrimNow: () =>
            {
                Interlocked.Increment(ref checkCount);
                firstCheck.Set();
                return false;
            },
            releaseUiCaches: () => { },
            compactAndTrim: () => Interlocked.Increment(ref trimCount),
            retryDelays:
            [
                TimeSpan.FromMilliseconds(60),
                TimeSpan.FromMilliseconds(80),
                TimeSpan.FromMilliseconds(100),
                TimeSpan.FromMilliseconds(120)
            ]);

        manager.ScheduleTrim(TimeSpan.FromMilliseconds(20));
        Assert.True(firstCheck.Wait(TimeSpan.FromSeconds(3)));

        manager.CancelPendingTrim();
        Thread.Sleep(200);

        Assert.Equal(1, Volatile.Read(ref checkCount));
        Assert.Equal(0, Volatile.Read(ref trimCount));
    }

    [Fact]
    public void TrayMemoryManager_NewScheduleResetsBackoffRetryBudget()
    {
        int checkCount = 0;
        int trimCount = 0;
        using var firstChainExhausted = new ManualResetEventSlim(false);
        using var secondChainTrimmed = new ManualResetEventSlim(false);
        using var manager = new TrayMemoryManager(
            canTrimNow: () =>
            {
                int current = Interlocked.Increment(ref checkCount);
                if (current == 3)
                {
                    firstChainExhausted.Set();
                }
                return current >= 5;
            },
            releaseUiCaches: () => { },
            compactAndTrim: () =>
            {
                Interlocked.Increment(ref trimCount);
                secondChainTrimmed.Set();
            },
            retryDelays:
            [
                TimeSpan.FromMilliseconds(20),
                TimeSpan.FromMilliseconds(30)
            ]);

        manager.ScheduleTrim(TimeSpan.FromMilliseconds(20));
        Assert.True(firstChainExhausted.Wait(TimeSpan.FromSeconds(3)));
        Thread.Sleep(100);
        Assert.Equal(3, Volatile.Read(ref checkCount));
        Assert.Equal(0, Volatile.Read(ref trimCount));

        manager.ScheduleTrim(TimeSpan.FromMilliseconds(20));
        Assert.True(secondChainTrimmed.Wait(TimeSpan.FromSeconds(3)), "Expected fresh schedule to reset retry budget.");
        Thread.Sleep(100);

        Assert.Equal(1, Volatile.Read(ref trimCount));
        Assert.Equal(6, Volatile.Read(ref checkCount));
    }

    [Fact]
    public void TrayMemoryManager_WithDispatcher_RetriesWhenIdleStateChangesBeforeUiCallback()
    {
        Exception? threadEx = null;
        int uiThreadId = 0;
        int releaseThreadId = 0;
        int trimThreadId = 0;
        int checkCount = 0;
        int releaseCount = 0;
        int trimCount = 0;
        using var trimmed = new ManualResetEventSlim(false);

        var thread = new Thread(() =>
        {
            try
            {
                uiThreadId = Environment.CurrentManagedThreadId;
                var dispatcher = Dispatcher.CurrentDispatcher;
                using var manager = new TrayMemoryManager(
                    canTrimNow: () => Interlocked.Increment(ref checkCount) != 2,
                    releaseUiCaches: () =>
                    {
                        Interlocked.Increment(ref releaseCount);
                        Volatile.Write(ref releaseThreadId, Environment.CurrentManagedThreadId);
                    },
                    compactAndTrim: () =>
                    {
                        Interlocked.Increment(ref trimCount);
                        Volatile.Write(ref trimThreadId, Environment.CurrentManagedThreadId);
                        trimmed.Set();
                        dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    },
                    dispatcher: dispatcher,
                    retryDelays:
                    [
                        TimeSpan.FromMilliseconds(30),
                        TimeSpan.FromMilliseconds(60)
                    ]);

                manager.ScheduleTrim(TimeSpan.FromMilliseconds(20));

                var watchdog = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Normal, (_, _) =>
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
                }, dispatcher);
                watchdog.Start();

                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadEx != null) throw threadEx;
        Assert.True(trimmed.IsSet, "Expected Dispatcher backoff retry to complete.");
        Assert.Equal(1, Volatile.Read(ref releaseCount));
        Assert.Equal(1, Volatile.Read(ref trimCount));
        Assert.Equal(uiThreadId, Volatile.Read(ref releaseThreadId));
        Assert.NotEqual(0, Volatile.Read(ref trimThreadId));
        Assert.NotEqual(uiThreadId, Volatile.Read(ref trimThreadId));
    }

    [Fact]
    public void MainViewModel_GatesAudioLevelUpdatesWhenMainWindowClosed()
    {
        string configPath = CreateTempConfigPath();
        try
        {
            var config = new ConfigService(configPath);
            var bt = new AudioLevelStubBluetoothManager();
            using var vm = new MainViewModel(config, bt);

            Assert.False(vm.IsMainWindowOpen);
            bt.RaiseAudioLevel(0.75f);
            Assert.Equal(0f, vm.CurrentAudioLevel);

            vm.IsMainWindowOpen = true;
            bt.RaiseAudioLevel(0.65f);
            Assert.Equal(0.65f, vm.CurrentAudioLevel, 3);

            vm.IsMainWindowOpen = false;
            Assert.Equal(0f, vm.CurrentAudioLevel);

            bt.RaiseAudioLevel(0.9f);
            Assert.Equal(0f, vm.CurrentAudioLevel);
        }
        finally
        {
            string? dir = Path.GetDirectoryName(configPath);
            if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void MappingViewModel_ReleaseUiCachesClearsApplicationsAndAllowsReload()
    {
        string configPath = CreateTempConfigPath();
        try
        {
            var config = new ConfigService(configPath);
            var mappingVm = new MappingViewModel(config);

            mappingVm.EnsureApplicationsLoaded();
            Assert.NotEmpty(mappingVm.AvailableApplications);
            Assert.True(InstalledApplicationCatalog.HasCachedEntries);

            mappingVm.ReleaseUiCaches();
            Assert.Empty(mappingVm.AvailableApplications);
            Assert.Null(mappingVm.SelectedInstalledApplication);
            Assert.Null(mappingVm.SelectedCustomApplicationCandidate);
            Assert.False(InstalledApplicationCatalog.HasCachedEntries);

            mappingVm.EnsureApplicationsLoaded();
            Assert.NotEmpty(mappingVm.AvailableApplications);
        }
        finally
        {
            InstalledApplicationCatalog.ClearCache();
            string? dir = Path.GetDirectoryName(configPath);
            if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void TrayMessageHost_CreatesLightweightHiddenWin32HandleAndDisposesCleanly()
    {
        Exception? threadEx = null;
        string configPath = CreateTempConfigPath();
        var thread = new Thread(() =>
        {
            try
            {
                var config = new ConfigService(configPath);
                var bt = new AudioLevelStubBluetoothManager();
                using var vm = new MainViewModel(config, bt);
                using var host = new TrayMessageHost(
                    vm,
                    Dispatcher.CurrentDispatcher,
                    onShowMainWindow: () => { },
                    onExitRequested: () => { },
                    onSystemSettingsChanged: () => { },
                    onSystemShutdownDetected: () => { },
                    onSystemShutdownConfirmed: () => { },
                    ensureUiThemeApplied: () => { },
                    onTransientWindowClosed: () => { },
                    createTrayIcon: false);

                Assert.NotEqual((nint)0, host.Handle);
                Assert.False(host.HasTransientWindowsOpen);
                host.Dispose();
                Assert.Equal((nint)0, host.Handle);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        string? dir = Path.GetDirectoryName(configPath);
        if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true);

        if (threadEx != null) throw threadEx;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [Fact]
    public void TrayMessageHost_DoubleClickTrayIcon_DefersAndCoalescesShowMainWindow()
    {
        const uint wmTrayIcon = 0x0400 + 101;
        const int wmLButtonUp = 0x0202;
        const int wmLButtonDblClk = 0x0203;

        Exception? threadEx = null;
        string configPath = CreateTempConfigPath();
        var thread = new Thread(() =>
        {
            try
            {
                static void PumpDispatcher()
                {
                    var frame = new DispatcherFrame();
                    Dispatcher.CurrentDispatcher.BeginInvoke(
                        DispatcherPriority.Background,
                        new Action(() => frame.Continue = false));
                    Dispatcher.PushFrame(frame);
                }

                var config = new ConfigService(configPath);
                var bt = new AudioLevelStubBluetoothManager();
                using var vm = new MainViewModel(config, bt);
                int showCalls = 0;
                using var host = new TrayMessageHost(
                    vm,
                    Dispatcher.CurrentDispatcher,
                    onShowMainWindow: () => showCalls++,
                    onExitRequested: () => { },
                    onSystemSettingsChanged: () => { },
                    onSystemShutdownDetected: () => { },
                    onSystemShutdownConfirmed: () => { },
                    ensureUiThemeApplied: () => { },
                    onTransientWindowClosed: () => { },
                    createTrayIcon: false);

                // Simulate rapid double-click sequence: WM_LBUTTONUP -> WM_LBUTTONDBLCLK -> WM_LBUTTONUP.
                SendMessageW(host.Handle, wmTrayIcon, IntPtr.Zero, (IntPtr)wmLButtonUp);
                SendMessageW(host.Handle, wmTrayIcon, IntPtr.Zero, (IntPtr)wmLButtonDblClk);
                SendMessageW(host.Handle, wmTrayIcon, IntPtr.Zero, (IntPtr)wmLButtonUp);

                // Must never invoke ShowOrRestoreMainWindow synchronously inside WndProc.
                Assert.Equal(0, showCalls);

                // Queued calls must coalesce into a single deferred restore.
                PumpDispatcher();
                Assert.Equal(1, showCalls);

                // A subsequent click after the first restore completes schedules cleanly.
                SendMessageW(host.Handle, wmTrayIcon, IntPtr.Zero, (IntPtr)wmLButtonUp);
                Assert.Equal(1, showCalls);
                PumpDispatcher();
                Assert.Equal(2, showCalls);

                // Standalone WM_LBUTTONDBLCLK does not trigger a duplicate restore.
                SendMessageW(host.Handle, wmTrayIcon, IntPtr.Zero, (IntPtr)wmLButtonDblClk);
                PumpDispatcher();
                Assert.Equal(2, showCalls);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        string? dir = Path.GetDirectoryName(configPath);
        if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true);

        if (threadEx != null) throw threadEx;
    }

    [Fact]
    public void TrayMessageHost_ClickDuringRestoreMessagePump_IsCoalescedWithoutRedundantRestore()
    {
        const uint wmTrayIcon = 0x0400 + 101;
        const int wmLButtonUp = 0x0202;
        const int wmLButtonDblClk = 0x0203;

        Exception? threadEx = null;
        string configPath = CreateTempConfigPath();
        var thread = new Thread(() =>
        {
            try
            {
                static void PumpDispatcher()
                {
                    var frame = new DispatcherFrame();
                    Dispatcher.CurrentDispatcher.BeginInvoke(
                        DispatcherPriority.Background,
                        new Action(() => frame.Continue = false));
                    Dispatcher.PushFrame(frame);
                }

                var config = new ConfigService(configPath);
                var bt = new AudioLevelStubBluetoothManager();
                using var vm = new MainViewModel(config, bt);
                int showCalls = 0;
                TrayMessageHost? host = null;
                host = new TrayMessageHost(
                    vm,
                    Dispatcher.CurrentDispatcher,
                    onShowMainWindow: () =>
                    {
                        showCalls++;
                        if (showCalls == 1 && host != null)
                        {
                            // Simulate the second half of a double-click arriving while
                            // Window.Show() -> CreateSourceWindow() is pumping Win32 messages.
                            SendMessageW(host.Handle, wmTrayIcon, IntPtr.Zero, (IntPtr)wmLButtonDblClk);
                            SendMessageW(host.Handle, wmTrayIcon, IntPtr.Zero, (IntPtr)wmLButtonUp);
                            PumpDispatcher();
                        }
                    },
                    onExitRequested: () => { },
                    onSystemSettingsChanged: () => { },
                    onSystemShutdownDetected: () => { },
                    onSystemShutdownConfirmed: () => { },
                    ensureUiThemeApplied: () => { },
                    onTransientWindowClosed: () => { },
                    createTrayIcon: false);

                using (host)
                {
                    SendMessageW(host.Handle, wmTrayIcon, IntPtr.Zero, (IntPtr)wmLButtonUp);
                    Assert.Equal(0, showCalls);

                    // Even after pumping inside and outside the restore callback, the mid-restore
                    // double-click messages must be coalesced with no redundant second restore.
                    PumpDispatcher();
                    Assert.Equal(1, showCalls);

                    // Once the first restore finishes, a subsequent click schedules normally.
                    SendMessageW(host.Handle, wmTrayIcon, IntPtr.Zero, (IntPtr)wmLButtonUp);
                    PumpDispatcher();
                    Assert.Equal(2, showCalls);
                }
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        string? dir = Path.GetDirectoryName(configPath);
        if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true);

        if (threadEx != null) throw threadEx;
    }

    [Fact]
    public void TrayMessageHost_RightClickTrayIcon_DefersAndCoalescesContextMenuAndCommands()
    {
        const uint wmTrayIcon = 0x0400 + 101;
        const int wmRButtonUp = 0x0205;
        const int cmdExit = 3;

        Exception? threadEx = null;
        string configPath = CreateTempConfigPath();
        var thread = new Thread(() =>
        {
            try
            {
                static void PumpDispatcher()
                {
                    var frame = new DispatcherFrame();
                    Dispatcher.CurrentDispatcher.BeginInvoke(
                        DispatcherPriority.Background,
                        new Action(() => frame.Continue = false));
                    Dispatcher.PushFrame(frame);
                }

                var config = new ConfigService(configPath);
                var bt = new AudioLevelStubBluetoothManager();
                using var vm = new MainViewModel(config, bt);
                int menuCalls = 0;
                int exitCalls = 0;
                int exitCallsDuringMenu = -1;
                TrayMessageHost? host = null;
                host = new TrayMessageHost(
                    vm,
                    Dispatcher.CurrentDispatcher,
                    onShowMainWindow: () => { },
                    onExitRequested: () => exitCalls++,
                    onSystemSettingsChanged: () => { },
                    onSystemShutdownDetected: () => { },
                    onSystemShutdownConfirmed: () => { },
                    ensureUiThemeApplied: () => { },
                    onTransientWindowClosed: () => { },
                    createTrayIcon: false)
                {
                    TrackContextMenuForTest = () =>
                    {
                        menuCalls++;
                        if (menuCalls == 1 && host != null)
                        {
                            // Re-entrant right-clicks while the menu is open must be coalesced.
                            SendMessageW(host.Handle, wmTrayIcon, IntPtr.Zero, (IntPtr)wmRButtonUp);
                            PumpDispatcher();
                        }
                        exitCallsDuringMenu = exitCalls;
                        return cmdExit;
                    }
                };

                using (host)
                {
                    SendMessageW(host.Handle, wmTrayIcon, IntPtr.Zero, (IntPtr)wmRButtonUp);
                    SendMessageW(host.Handle, wmTrayIcon, IntPtr.Zero, (IntPtr)wmRButtonUp);

                    // Must never run TrackPopupMenuEx synchronously inside WndProc.
                    Assert.Equal(0, menuCalls);
                    Assert.Equal(0, exitCalls);

                    PumpDispatcher();
                    Assert.Equal(1, menuCalls);
                    // Exit command must be deferred out of the menu call itself.
                    Assert.Equal(0, exitCallsDuringMenu);
                    PumpDispatcher();
                    Assert.Equal(1, exitCalls);
                }
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        string? dir = Path.GetDirectoryName(configPath);
        if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true);

        if (threadEx != null) throw threadEx;
    }

    [Fact]
    public void TrayContextMenuWindow_NonModalSelectionAndEscape_DispatchesAndClosesCleanly()
    {
        Exception? threadEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                int selected = 0;
                var selectMenu = new RemoteBuddy.App.Views.TrayContextMenuWindow(cmd => selected = cmd);
                selectMenu.ShowAtCursor(120, 120);
                Assert.True(selectMenu.IsVisible);

                selectMenu.SelectCommandForTest(RemoteBuddy.App.Views.TrayContextMenuWindow.CommandResetVoice);
                Assert.Equal(RemoteBuddy.App.Views.TrayContextMenuWindow.CommandResetVoice, selectMenu.SelectedCommand);
                Assert.Equal(RemoteBuddy.App.Views.TrayContextMenuWindow.CommandResetVoice, selected);
                Assert.False(selectMenu.IsVisible);

                int escapeSelected = 0;
                var escapeMenu = new RemoteBuddy.App.Views.TrayContextMenuWindow(cmd => escapeSelected = cmd);
                escapeMenu.ShowAtCursor(120, 120);
                Assert.True(escapeMenu.IsVisible);

                var escArgs = new System.Windows.Input.KeyEventArgs(
                    System.Windows.Input.Keyboard.PrimaryDevice,
                    System.Windows.PresentationSource.FromVisual(escapeMenu)!,
                    0,
                    System.Windows.Input.Key.Escape)
                {
                    RoutedEvent = System.Windows.UIElement.PreviewKeyDownEvent
                };
                escapeMenu.RaiseEvent(escArgs);
                Assert.Equal(0, escapeMenu.SelectedCommand);
                Assert.Equal(0, escapeSelected);
                Assert.False(escapeMenu.IsVisible);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadEx != null) throw threadEx;
    }

    [Fact]
    public void TrayVoiceModeMenuBuilder_BuildsEmptyAndPopulatedStates()
    {
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
            var emptyZh = TrayVoiceModeMenuBuilder.Build(new VoiceInputModes(), isEnabled: true);
            Assert.True(emptyZh.IsEmpty);
            Assert.Equal(AppLocalization.Get("Tray_Menu_VoiceInputMode_None"), emptyZh.EmptyLabel);

            AppLocalization.SetLanguage(AppLocalization.EnglishCode);
            var emptyEn = TrayVoiceModeMenuBuilder.Build(new VoiceInputModes(), isEnabled: true);
            Assert.True(emptyEn.IsEmpty);
            Assert.Equal(AppLocalization.Get("Tray_Menu_VoiceInputMode_None"), emptyEn.EmptyLabel);

            var modes = new VoiceInputModes();
            Assert.True(modes.Save(new VoiceInputMode
            {
                Tool = TargetInputTool.WeChatInput,
                TriggerMode = VoiceTriggerMode.HoldToTalk,
                Shortcut = "Ctrl+F5",
                Name = "微信语音"
            }, 0));
            Assert.True(modes.Save(new VoiceInputMode
            {
                Tool = TargetInputTool.DoubaoInput,
                TriggerMode = VoiceTriggerMode.HoldToTalk,
                Shortcut = "RAlt",
                Name = "豆包翻译"
            }, 1));
            Assert.True(modes.Select(1));

            var enabledState = TrayVoiceModeMenuBuilder.Build(modes, isEnabled: true);
            Assert.False(enabledState.IsEmpty);
            Assert.Equal(["微信语音", "豆包翻译"], enabledState.Items.Select(i => i.DisplayName));
            Assert.Equal([false, true], enabledState.Items.Select(i => i.IsActive));
            Assert.All(enabledState.Items, item => Assert.True(item.IsEnabled));

            var disabledState = TrayVoiceModeMenuBuilder.Build(modes, isEnabled: false);
            Assert.All(disabledState.Items, item => Assert.False(item.IsEnabled));
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public void TrayContextMenuWindow_VoiceModeSubmenu_PopulatesAndDispatchesSelection()
    {
        Exception? threadEx = null;
        string previousLanguage = AppLocalization.LanguageSetting;
        var thread = new Thread(() =>
        {
            try
            {
                AppLocalization.SetLanguage(AppLocalization.ChineseCode);

                var emptyMenu = new TrayContextMenuWindow(_ => { }, TrayVoiceModeMenuBuilder.Build(new VoiceInputModes(), isEnabled: true));
                var emptyBtn = Assert.Single(emptyMenu.VoiceModeSubmenuButtonsForTest);
                Assert.False(emptyBtn.IsEnabled);
                Assert.Equal(AppLocalization.Get("Tray_Menu_VoiceInputMode_None"), emptyBtn.Content);
                emptyMenu.Close();

                var modes = new VoiceInputModes();
                modes.Save(new VoiceInputMode { Tool = TargetInputTool.WeChatInput, Shortcut = "Ctrl+F5", Name = "微信语音" }, 0);
                modes.Save(new VoiceInputMode { Tool = TargetInputTool.DoubaoInput, Shortcut = "RAlt", Name = "豆包翻译" }, 1);
                modes.Select(0);

                var disabledMenu = new TrayContextMenuWindow(_ => { }, TrayVoiceModeMenuBuilder.Build(modes, isEnabled: false));
                Assert.Equal(2, disabledMenu.VoiceModeSubmenuButtonsForTest.Count);
                Assert.All(disabledMenu.VoiceModeSubmenuButtonsForTest, btn => Assert.False(btn.IsEnabled));
                disabledMenu.Close();

                int selected = 0;
                var menu = new TrayContextMenuWindow(cmd => selected = cmd, TrayVoiceModeMenuBuilder.Build(modes, isEnabled: true));
                menu.ShowAtCursor(120, 120);
                menu.OpenVoiceModeSubmenuForTest();
                Assert.True(menu.IsVoiceModeSubmenuOpenForTest);

                Assert.Equal(2, menu.VoiceModeSubmenuButtonsForTest.Count);
                var firstGrid = Assert.IsType<Grid>(menu.VoiceModeSubmenuButtonsForTest[0].Content);
                var secondGrid = Assert.IsType<Grid>(menu.VoiceModeSubmenuButtonsForTest[1].Content);
                Assert.Equal("✓", Assert.IsType<TextBlock>(firstGrid.Children[0]).Text);
                Assert.Equal(string.Empty, Assert.IsType<TextBlock>(secondGrid.Children[0]).Text);

                menu.SelectVoiceModeForTest(1);
                Assert.Equal(TrayContextMenuWindow.CommandSelectVoiceModeBase + 1, selected);
                Assert.False(menu.IsVoiceModeSubmenuOpenForTest);
                Assert.False(menu.IsVisible);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                AppLocalization.SetLanguage(previousLanguage);
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadEx != null) throw threadEx;
    }

    [Fact]
    public void TrayMessageHost_VoiceModeCommand_SwitchesVoiceInputMode()
    {
        const uint wmTrayIcon = 0x0400 + 101;
        const int wmRButtonUp = 0x0205;

        Exception? threadEx = null;
        string configPath = CreateTempConfigPath();
        var thread = new Thread(() =>
        {
            try
            {
                static void PumpDispatcher()
                {
                    var frame = new DispatcherFrame();
                    Dispatcher.CurrentDispatcher.BeginInvoke(
                        DispatcherPriority.Background,
                        new Action(() => frame.Continue = false));
                    Dispatcher.PushFrame(frame);
                }

                var config = new ConfigService(configPath);
                config.Update(cfg =>
                {
                    cfg.HasCompletedOnboarding = true;
                    cfg.VoiceInputModes.Save(new VoiceInputMode { Tool = TargetInputTool.WeChatInput, Shortcut = "Ctrl+F5", Name = "微信语音" }, 0);
                    cfg.VoiceInputModes.Save(new VoiceInputMode { Tool = TargetInputTool.DoubaoInput, Shortcut = "RAlt", Name = "豆包翻译" }, 1);
                    cfg.SyncInputToolFromActiveVoiceMode();
                });

                var bt = new AudioLevelStubBluetoothManager();
                using var vm = new MainViewModel(config, bt);
                Assert.Equal(0, config.Current.VoiceInputModes.ActiveIndex);

                using var host = new TrayMessageHost(
                    vm,
                    Dispatcher.CurrentDispatcher,
                    onShowMainWindow: () => { },
                    onExitRequested: () => { },
                    onSystemSettingsChanged: () => { },
                    onSystemShutdownDetected: () => { },
                    onSystemShutdownConfirmed: () => { },
                    ensureUiThemeApplied: () => { },
                    onTransientWindowClosed: () => { },
                    createTrayIcon: false)
                {
                    TrackContextMenuForTest = () => TrayContextMenuWindow.CommandSelectVoiceModeBase + 1
                };

                SendMessageW(host.Handle, wmTrayIcon, IntPtr.Zero, (IntPtr)wmRButtonUp);
                PumpDispatcher();
                PumpDispatcher();

                Assert.Equal(1, config.Current.VoiceInputModes.ActiveIndex);
                Assert.Equal(TargetInputTool.DoubaoInput, config.Current.InputTool.Tool);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        string? dir = Path.GetDirectoryName(configPath);
        if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true);

        if (threadEx != null) throw threadEx;
    }

    [Fact]
    public void RemoteMappingCanvasControl_UnloadedDetachesViewModelAndAllowsCollection()
    {
        Exception? threadEx = null;
        string configPath = CreateTempConfigPath();
        var thread = new Thread(() =>
        {
            try
            {
                var config = new ConfigService(configPath);
                config.Update(c => c.Devices.Add(new RemoteDevice
                {
                    Id = "g9n9n-1",
                    Name = "Chromecast Remote",
                    BluetoothAddress = 0x112233445566,
                    ModelType = RemoteModelType.GoogleG9N9N
                }));
                var mappingVm = new MappingViewModel(config);

                WeakReference CreateAndUnloadCanvas()
                {
                    var canvas = new RemoteMappingCanvasControl { DataContext = mappingVm };
                    var img = FindVisualChild<Image>(canvas);
                    Assert.NotNull(img);
                    var bitmap = Assert.IsType<BitmapImage>(img!.Source);
                    Assert.True(bitmap.DecodePixelWidth > 0 && bitmap.PixelWidth < 724,
                        $"Expected downsampled G9N9N illustration width < 724, got {bitmap.PixelWidth}");
                    canvas.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent, canvas));
                    return new WeakReference(canvas);
                }

                WeakReference weakCanvas = CreateAndUnloadCanvas();

                for (int i = 0; i < 5 && weakCanvas.IsAlive; i++)
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                    GC.WaitForPendingFinalizers();
                }

                Assert.False(weakCanvas.IsAlive, "RemoteMappingCanvasControl should not be retained by MappingViewModel after Unloaded.");
                GC.KeepAlive(mappingVm);
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        string? dir = Path.GetDirectoryName(configPath);
        if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true);

        if (threadEx != null) throw threadEx;
    }

    [Fact]
    public void AboutPage_DecodesAppIconAtDownsampledPixelWidth()
    {
        Exception? threadEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                var resources = new ResourceDictionary
                {
                    ["PrimaryTextBrush"] = Brushes.White,
                    ["SecondaryTextBrush"] = Brushes.Gray,
                    ["CardBackgroundBrush"] = Brushes.Black,
                    ["BorderColorBrush"] = Brushes.DarkGray,
                    ["StringToVisibilityConverter"] = new App.Converters.StringToVisibilityConverter(),
                    ["BoolToVisibilityConverter"] = new App.Converters.BoolToVisibilityConverter(),
                    ["ThemeBrushConverter"] = new App.Resources.ThemeBrushConverter()
                };

                var page = new AboutPage(resources);
                var logoBitmap = Assert.IsType<BitmapImage>(page.AppHeroLogoImage.Source);
                Assert.Equal(168, logoBitmap.DecodePixelWidth);
                Assert.True(logoBitmap.PixelWidth <= 168, $"Expected downsampled app icon width <= 168, got {logoBitmap.PixelWidth}");

                var weChatBitmap = Assert.IsType<BitmapImage>(page.WeChatSponsorQrImage.Source);
                Assert.Equal(224, weChatBitmap.DecodePixelWidth);
                Assert.True(weChatBitmap.PixelWidth <= 224, $"Expected downsampled WeChat QR width <= 224, got {weChatBitmap.PixelWidth}");

                var alipayBitmap = Assert.IsType<BitmapImage>(page.AlipaySponsorQrImage.Source);
                Assert.Equal(224, alipayBitmap.DecodePixelWidth);
                Assert.True(alipayBitmap.PixelWidth <= 224, $"Expected downsampled Alipay QR width <= 224, got {alipayBitmap.PixelWidth}");
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadEx != null) throw threadEx;
    }

    [Fact]
    public void TrayMemoryManager_ReleasesUiCachesWhileVoiceBlocksCompactAndKeepsRetrying()
    {
        int releaseCount = 0;
        int trimCount = 0;
        int checkCount = 0;
        using var released = new ManualResetEventSlim(false);
        using var manager = new TrayMemoryManager(
            canTrimNow: () =>
            {
                Interlocked.Increment(ref checkCount);
                return false;
            },
            releaseUiCaches: () =>
            {
                Interlocked.Increment(ref releaseCount);
                released.Set();
            },
            compactAndTrim: () => Interlocked.Increment(ref trimCount),
            retryDelays:
            [
                TimeSpan.FromMilliseconds(20),
                TimeSpan.FromMilliseconds(40)
            ],
            canReleaseCaches: () => true,
            keepRetryingAfterBackoff: true);

        manager.ScheduleTrim(TimeSpan.FromMilliseconds(20));

        Assert.True(released.Wait(TimeSpan.FromSeconds(3)), "Expected UI caches to be released even when compact is deferred.");
        Thread.Sleep(300);

        Assert.True(Volatile.Read(ref checkCount) >= 6, "Expected deferred trim to keep polling after the backoff budget.");
        Assert.True(Volatile.Read(ref releaseCount) >= 2);
        Assert.Equal(0, Volatile.Read(ref trimCount));
    }

    [Fact]
    public void TrayMemoryManager_CompactsOnceVoiceEndsAfterBackoffExhaustion()
    {
        int checkCount = 0;
        int trimCount = 0;
        using var trimmed = new ManualResetEventSlim(false);
        using var manager = new TrayMemoryManager(
            canTrimNow: () => Volatile.Read(ref checkCount) >= 5,
            releaseUiCaches: () => Interlocked.Increment(ref checkCount),
            compactAndTrim: () =>
            {
                Interlocked.Increment(ref trimCount);
                trimmed.Set();
            },
            retryDelays:
            [
                TimeSpan.FromMilliseconds(20),
                TimeSpan.FromMilliseconds(40)
            ],
            canReleaseCaches: () => true,
            keepRetryingAfterBackoff: true);

        manager.ScheduleTrim(TimeSpan.FromMilliseconds(20));

        Assert.True(trimmed.Wait(TimeSpan.FromSeconds(3)), "Expected trim to run once voice ended, even after backoff budget was spent.");
        Assert.Equal(1, Volatile.Read(ref trimCount));
    }

    [Fact]
    public void TrayMemoryManager_StopsRetryingAfterSuccessfulTrim()
    {
        int trimCount = 0;
        using var trimmed = new ManualResetEventSlim(false);
        using var manager = new TrayMemoryManager(
            canTrimNow: () => true,
            releaseUiCaches: () => { },
            compactAndTrim: () =>
            {
                Interlocked.Increment(ref trimCount);
                trimmed.Set();
            },
            retryDelays: [TimeSpan.FromMilliseconds(20)],
            keepRetryingAfterBackoff: true);

        manager.ScheduleTrim(TimeSpan.Zero);
        Assert.True(trimmed.Wait(TimeSpan.FromSeconds(3)));
        Thread.Sleep(150);

        Assert.Equal(1, Volatile.Read(ref trimCount));
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) return match;
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject dep && FindVisualChild<T>(dep) is { } found)
            {
                return found;
            }
        }
        return null;
    }
}
