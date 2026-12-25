// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Concurrent;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Platform.Windows.Bluetooth;
using Xunit;

namespace RemoteBuddy.Tests;

public class BluetoothAutoReconnectTests
{
    private sealed class RecordingBluetoothManager : IBluetoothManager
    {
        public bool IsScanning { get; private set; }
        public bool IsConnected { get; set; }
        public bool IsReady { get; set; }
        public bool IsStreaming => false;
        public float CurrentGain { get; set; } = RemoteDevice.DefaultMicrophoneGain;
        public BluetoothSessionState SessionState => BluetoothSessionState.Idle;
        public string ConnectedDeviceName => string.Empty;
        public ulong ConnectedDeviceAddress => 0;
        public Guid? ConnectedDeviceContainerId => null;
        public RemoteDeviceInformation? ConnectedDeviceInformation => null;
        public G9N9NVoiceButtonMode VoiceButtonMode { get; set; } = G9N9NVoiceButtonMode.SmartToggle;

        public List<ulong[]> TargetUpdates { get; } = [];
        public int SystemResumeCount { get; private set; }
        public List<ulong?> HidArrivals { get; } = [];
        public Dictionary<ulong, RemoteConnectionDisplayState> DisplayStates { get; } = [];

        public event Action<RemoteDevice>? DeviceDiscovered { add { } remove { } }
        public event Action<ulong, bool, string>? ConnectionStatusChanged { add { } remove { } }
        public event Action<ulong, RemoteConnectionDisplayState>? ConnectionDisplayStateChanged;

        public RemoteConnectionDisplayState GetDeviceConnectionState(ulong address) =>
            DisplayStates.TryGetValue(address, out var state)
                ? state
                : (IsConnected && address == ConnectedDeviceAddress ? RemoteConnectionDisplayState.Connected : RemoteConnectionDisplayState.Disconnected);

        public void SetDisplayState(ulong address, RemoteConnectionDisplayState state)
        {
            DisplayStates[address] = state;
            ConnectionDisplayStateChanged?.Invoke(address, state);
        }
        public event Action<ulong>? ConnectedDeviceInformationChanged { add { } remove { } }
        public event Action<ulong, float>? AudioLevelChanged { add { } remove { } }
        public event Action<ulong>? VoiceButtonPressed { add { } remove { } }
        public event Action<ulong>? VoiceSessionStarted { add { } remove { } }
        public event Action<ulong>? VoiceSessionEnded { add { } remove { } }

        public void StartScanning() => IsScanning = true;
        public void StopScanning() => IsScanning = false;
        public Task DiscoverPairedRemotesAsync() => Task.CompletedTask;
        public void StartScan() => StartScanning();
        public void StopScan() => StopScanning();
        public Task<bool> ConnectAsync(ulong bluetoothAddress) => Task.FromResult(true);
        public void Disconnect() { }
        public Task<bool> StartVoiceSessionAsync() => Task.FromResult(true);
        public Task<bool> StopVoiceSessionAsync() => Task.FromResult(true);

        public void SetAutoReconnectTargets(IEnumerable<ulong> addresses) =>
            TargetUpdates.Add(addresses.ToArray());

        public void NotifySystemResume() => SystemResumeCount++;
        public void NotifyHidDeviceArrival(ulong? address = null) => HidArrivals.Add(address);
        public void Dispose() { }
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 2000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!predicate())
        {
            if (DateTime.UtcNow >= deadline)
            {
                Assert.Fail($"Condition was not met within {timeoutMs}ms.");
            }
            await Task.Delay(10);
        }
    }

    [Theory]
    [InlineData("BluetoothLE#BluetoothLE00:93:37:a5:2d:ea-c0:5d:39:f8:6e:0c", null, 0xC05D39F86E0CUL)]
    [InlineData("BluetoothLE#BluetoothLE00:93:37:a5:2d:ea-47:54:51:4c:6f:cc", "47:54:51:4c:6f:cc", 0x4754514C6FCCUL)]
    [InlineData("unrelated-id", "c0-5d-39-f8-6e-0c", 0xC05D39F86E0CUL)]
    [InlineData("unrelated-id", "c05d39f86e0c", 0xC05D39F86E0CUL)]
    public void TryParseBluetoothAddress_ParsesAepPropertiesAndDeviceIds(string deviceId, string? propAddr, ulong expected)
    {
        var props = new Dictionary<string, object>();
        if (propAddr != null)
        {
            props[WinRtBluetoothConnectionWatcher.AepDeviceAddressKey] = propAddr;
        }

        bool ok = WinRtBluetoothConnectionWatcher.TryParseBluetoothAddress(deviceId, props, out ulong actual);

        Assert.True(ok);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void TryParseBluetoothAddress_AndIsConnected_RejectInvalidAndExtractState()
    {
        Assert.False(WinRtBluetoothConnectionWatcher.TryParseBluetoothAddress("invalid", null, out _));
        Assert.False(WinRtBluetoothConnectionWatcher.TryParseBluetoothAddress("bt-00:00:00:00:00:00", null, out _));

        var connectedProps = new Dictionary<string, object>
        {
            [WinRtBluetoothConnectionWatcher.AepIsConnectedKey] = true
        };
        Assert.True(WinRtBluetoothConnectionWatcher.TryParseIsConnected(connectedProps, out bool isConnected));
        Assert.True(isConnected);

        var disconnectedProps = new Dictionary<string, object>
        {
            [WinRtBluetoothConnectionWatcher.AepIsConnectedKey] = false
        };
        Assert.True(WinRtBluetoothConnectionWatcher.TryParseIsConnected(disconnectedProps, out bool isDisconnected));
        Assert.False(isDisconnected);

        Assert.False(WinRtBluetoothConnectionWatcher.TryParseIsConnected(new Dictionary<string, object>(), out _));
    }

    [Fact]
    public async Task OnOsDeviceConnected_ConnectsTrackedDisconnectedTarget_AndIgnoresUntrackedOrReady()
    {
        const ulong tracked = 0xC05D39F86E0C;
        const ulong readyAddr = 0x4754514C6FCC;
        const ulong untracked = 0x112233445566;

        var readySet = new HashSet<ulong> { readyAddr };
        var connectCalls = new ConcurrentQueue<ulong>();

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: addr => readySet.Contains(addr),
            isDeviceOsConnectedAsync: _ => Task.FromResult(true),
            connectImplAsync: addr =>
            {
                connectCalls.Enqueue(addr);
                readySet.Add(addr);
                return Task.FromResult(true);
            });

        coordinator.SetTargets([tracked, readyAddr]);

        coordinator.OnOsDeviceConnected(untracked, "aep_updated");
        coordinator.OnOsDeviceConnected(readyAddr, "aep_updated");
        coordinator.OnOsDeviceConnected(tracked, "aep_updated");

        await WaitUntilAsync(() => connectCalls.Count == 1);
        await Task.Delay(50);

        Assert.Single(connectCalls);
        Assert.True(connectCalls.TryDequeue(out ulong connected));
        Assert.Equal(tracked, connected);
    }

    [Fact]
    public async Task ConnectAsync_AndOsConnected_DeduplicateInFlightAttempt()
    {
        const ulong addr = 0xC05D39F86E0C;
        int connectAttempts = 0;
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => false,
            isDeviceOsConnectedAsync: _ => Task.FromResult(true),
            connectImplAsync: _ =>
            {
                Interlocked.Increment(ref connectAttempts);
                return gate.Task;
            });

        coordinator.SetTargets([addr]);

        var first = coordinator.ConnectAsync(addr);
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        var second = coordinator.ConnectAsync(addr);

        Assert.Equal(1, Volatile.Read(ref connectAttempts));

        gate.SetResult(true);
        Assert.True(await first);
        Assert.True(await second);
        Assert.Equal(1, Volatile.Read(ref connectAttempts));
    }

    [Fact]
    public async Task MarkUserDisconnected_SuppressesAutoReconnect_UntilExplicitConnect()
    {
        const ulong addr = 0xC05D39F86E0C;
        int connectAttempts = 0;
        bool ready = false;

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => ready,
            isDeviceOsConnectedAsync: _ => Task.FromResult(true),
            connectImplAsync: _ =>
            {
                Interlocked.Increment(ref connectAttempts);
                ready = true;
                return Task.FromResult(true);
            },
            delayAsync: (_, ct) => Task.Delay(1, ct));

        coordinator.SetTargets([addr]);
        coordinator.MarkUserDisconnected(addr);

        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        coordinator.OnConnectionStatusChanged(addr, false);
        coordinator.NotifySystemResume();
        coordinator.NotifyHidDeviceArrival();
        await Task.Delay(60);

        Assert.Equal(0, Volatile.Read(ref connectAttempts));

        Assert.True(await coordinator.ConnectAsync(addr));
        Assert.Equal(1, Volatile.Read(ref connectAttempts));

        // After explicit reconnect and subsequent unexpected disconnect, auto-reconnect works again.
        ready = false;
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        await WaitUntilAsync(() => Volatile.Read(ref connectAttempts) == 2);
    }

    [Fact]
    public async Task ConnectAsync_ReportsTimeoutBeforeAcquiringDevice()
    {
        const ulong address = 0xC05D39F86E0C;
        using var manager = new WinRtBluetoothManager();
        var notifications = new List<(ulong Address, bool Connected, string Reason)>();
        manager.ConnectionStatusChanged += (remote, connected, reason) => notifications.Add((remote, connected, reason));

        bool connected = await manager.ConnectAsync(address, TimeSpan.FromMilliseconds(20), async token =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException("Device acquisition should time out.");
        }).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(connected);
        Assert.Equal((address, false, "蓝牙语音服务协商超时"), Assert.Single(notifications));
    }

    [Fact]
    public async Task GattHandshakeCancellationDoesNotWaitForOldResultAndDiscardsItOnArrival()
    {
        var request = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        var discarded = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var canceled = new CancellationTokenSource();
        Task<object> wait = WinRtBluetoothManager.AwaitGattResultAsync(
            request.Task, canceled.Token, value => discarded.TrySetResult(value));

        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait.WaitAsync(TimeSpan.FromSeconds(1)));
        Assert.False(request.Task.IsCompleted);

        var lateResult = new object();
        request.SetResult(lateResult);
        Assert.Same(lateResult, await discarded.Task.WaitAsync(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task ConnectAsync_AfterInvalidatedInFlight_WaitsAndStartsFreshAttempt()
    {
        const ulong addr = 0xC05D39F86E0C;
        int attempts = 0;
        var firstGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => false,
            isDeviceOsConnectedAsync: _ => Task.FromResult(false),
            connectImplAsync: _ =>
            {
                int n = Interlocked.Increment(ref attempts);
                return n == 1 ? firstGate.Task : Task.FromResult(true);
            });

        coordinator.SetTargets([addr]);
        var staleTask = coordinator.ConnectAsync(addr);
        coordinator.MarkUserDisconnected(addr);

        var freshTask = coordinator.ConnectAsync(addr);
        Assert.False(freshTask.IsCompleted);

        firstGate.SetResult(false);
        Assert.False(await staleTask);
        Assert.True(await freshTask);
        Assert.Equal(2, Volatile.Read(ref attempts));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QueuedConnectAfterInvalidatedInFlight_IsCancelledWhenUserLaterDisconnectsOrRemoves(bool removeDevice)
    {
        const ulong addr = 0xC05D39F86E0C;
        int attempts = 0;
        var firstGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => false,
            isDeviceOsConnectedAsync: _ => Task.FromResult(true),
            connectImplAsync: _ =>
            {
                Interlocked.Increment(ref attempts);
                return firstGate.Task;
            });

        coordinator.SetTargets([addr]);
        var firstTask = coordinator.ConnectAsync(addr);
        coordinator.MarkUserDisconnected(addr);

        // User queues a new Connect while the invalidated one is still ending, then clicks Disconnect or Remove.
        var queuedConnectTask = coordinator.ConnectAsync(addr);
        if (removeDevice)
        {
            coordinator.RemoveTarget(addr);
        }
        else
        {
            coordinator.MarkUserDisconnected(addr);
        }

        firstGate.SetResult(false);
        Assert.False(await firstTask);
        Assert.False(await queuedConnectTask);
        Assert.Equal(1, Volatile.Read(ref attempts));

        // Even if the OS subsequently reports online, neither removed nor user-disconnected target reconnects.
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        await Task.Delay(50);
        Assert.Equal(1, Volatile.Read(ref attempts));
        Assert.Equal(!removeDevice, coordinator.HasTargets);
    }

    [Fact]
    public async Task TransientFailureWhileOsConnected_RetriesBoundedTimes_AndStopsWhenOsDisconnects()
    {
        const ulong addr = 0xC05D39F86E0C;
        int attempts = 0;
        bool osConnected = true;
        bool ready = false;
        var recordedDelays = new ConcurrentQueue<int>();

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => ready,
            isDeviceOsConnectedAsync: _ => Task.FromResult(osConnected),
            connectImplAsync: _ =>
            {
                int n = Interlocked.Increment(ref attempts);
                if (n == 3)
                {
                    ready = true;
                    return Task.FromResult(true);
                }
                return Task.FromResult(false);
            },
            delayAsync: (ms, ct) =>
            {
                recordedDelays.Enqueue(ms);
                return Task.Delay(1, ct);
            });

        coordinator.SetTargets([addr]);
        coordinator.OnOsDeviceConnected(addr, "aep_updated");

        await WaitUntilAsync(() => ready);
        Assert.Equal(3, Volatile.Read(ref attempts));
        Assert.Equal([1000, 2000], recordedDelays.ToArray());

        // Now verify no retries occur when OS is disconnected.
        ready = false;
        osConnected = false;
        int baseline = Volatile.Read(ref attempts);
        coordinator.OnConnectionStatusChanged(addr, false);
        await Task.Delay(50);
        Assert.Equal(baseline, Volatile.Read(ref attempts));
    }

    [Fact]
    public async Task HidArrival_DoesNotBypassPendingRetryBackoff_OrExhaustedRetryCap()
    {
        const ulong addr = 0xC05D39F86E0C;
        int attempts = 0;
        long clockMs = 5000;
        var retryWaitGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => false,
            isDeviceOsConnectedAsync: _ => Task.FromResult(true),
            connectImplAsync: _ =>
            {
                Interlocked.Increment(ref attempts);
                return Task.FromResult(false);
            },
            delayAsync: async (ms, ct) =>
            {
                if (ms == BluetoothAutoReconnectCoordinator.RetryDelaysMs[0])
                {
                    await retryWaitGate.Task.WaitAsync(ct);
                }
                else
                {
                    await Task.Delay(1, ct);
                }
            },
            nowMs: () => clockMs);

        coordinator.SetTargets([addr]);
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        await WaitUntilAsync(() => Volatile.Read(ref attempts) == 1);

        // First retry backoff (1000ms) is still waiting; flood 6 HID arrival events.
        for (int i = 0; i < 6; i++)
        {
            clockMs += 5000;
            coordinator.NotifyHidDeviceArrival(addr);
            await Task.Delay(15);
        }

        Assert.Equal(1, Volatile.Read(ref attempts));

        // Let the bounded retry sequence finish (1 initial + 3 retries = 4 attempts total).
        retryWaitGate.SetResult(true);
        await WaitUntilAsync(() => Volatile.Read(ref attempts) == 4);

        // Retry budget is now exhausted; additional HID arrivals must not trigger extra attempts.
        for (int i = 0; i < 3; i++)
        {
            clockMs += 5000;
            coordinator.NotifyHidDeviceArrival(addr);
            await Task.Delay(15);
        }

        Assert.Equal(4, Volatile.Read(ref attempts));
    }

    [Fact]
    public async Task StaleOsConnectedProbe_IsDiscardedIfOfflineEventArrivedBeforeProbeReturned()
    {
        const ulong addr = 0xC05D39F86E0C;
        int attempts = 0;
        var probeEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeResultGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => false,
            isDeviceOsConnectedAsync: async _ =>
            {
                probeEntered.TrySetResult(true);
                return await probeResultGate.Task;
            },
            connectImplAsync: _ =>
            {
                Interlocked.Increment(ref attempts);
                return Task.FromResult(true);
            },
            delayAsync: (_, ct) => Task.Delay(1, ct));

        coordinator.SetTargets([addr]);
        coordinator.OnConnectionStatusChanged(addr, false);

        await probeEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // Device goes offline at the OS layer before the stale async probe finishes.
        coordinator.OnOsDeviceDisconnected(addr);
        probeResultGate.SetResult(true);

        await Task.Delay(60);
        Assert.Equal(0, Volatile.Read(ref attempts));
    }

    [Fact]
    public async Task NotifySystemResume_AndHidArrival_ReconnectOnlyOsConnectedTargets()
    {
        const ulong onlineAddr = 0xC05D39F86E0C;
        const ulong sleepingAddr = 0x4754514C6FCC;

        var readySet = new HashSet<ulong>();
        var osConnectedSet = new HashSet<ulong> { onlineAddr };
        var connectCalls = new ConcurrentQueue<ulong>();
        long clockMs = 5000;

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: addr => readySet.Contains(addr),
            isDeviceOsConnectedAsync: addr => Task.FromResult(osConnectedSet.Contains(addr)),
            connectImplAsync: addr =>
            {
                connectCalls.Enqueue(addr);
                readySet.Add(addr);
                return Task.FromResult(true);
            },
            delayAsync: (_, ct) => Task.Delay(1, ct),
            nowMs: () => clockMs);

        coordinator.SetTargets([onlineAddr, sleepingAddr]);
        coordinator.NotifySystemResume();

        await WaitUntilAsync(() => readySet.Contains(onlineAddr));
        await Task.Delay(40);
        Assert.DoesNotContain(sleepingAddr, connectCalls);

        // Now second remote wakes up and emits HID arrival scoped to that remote.
        osConnectedSet.Add(sleepingAddr);
        clockMs += 5000;
        coordinator.NotifyHidDeviceArrival(sleepingAddr);
        coordinator.NotifyHidDeviceArrival(sleepingAddr);

        await WaitUntilAsync(() => readySet.Contains(sleepingAddr));
        Assert.Equal(2, connectCalls.Count);
    }

    [Fact]
    public void MainViewModel_FiltersHidArrivalToKnownRemotes_AndForwardsResumeAndDeviceChanges()
    {
        string path = Path.Combine(Path.GetTempPath(), $"bt-reconnect-mvm-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var devA = new RemoteDevice { Id = "A", BluetoothAddress = 0xC05D39F86E0C, Name = "MI RC", ModelType = RemoteModelType.XiaomiRC003 };
            var devB = new RemoteDevice { Id = "B", BluetoothAddress = 0x4754514C6FCC, Name = "Chromecast Remote", ModelType = RemoteModelType.GoogleG9N9N };
            config.Current.Devices.Add(devA);
            config.Current.Devices.Add(devB);

            var bt = new RecordingBluetoothManager();
            var devicePaths = new Dictionary<IntPtr, string?>
            {
                [new IntPtr(0x1001)] = @"\\?\HID#VID_046D&PID_C52B&MI_00#7&1234&0&0000#{884b96c3-56ef-11d1-bc8c-00a0c91405dd}",
                [new IntPtr(0x1002)] = @"\\?\hid#{00001812-0000-1000-8000-00805f9b34fb}_dev_vid&012717_pid&32b8_rev&00a4_c05d39f86e0c#a&6c2ee57&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}\kbd",
                [new IntPtr(0x1003)] = @"\\?\HID#VID_18D1&PID_9450#7&5678&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}",
                [new IntPtr(0x1004)] = null
            };

            using var vm = new MainViewModel(config, bt)
            {
                RawDevicePathResolverForTest = h => devicePaths.GetValueOrDefault(h)
            };

            // Ordinary USB keyboard and unresolved handle must not trigger remote reconnect probes.
            vm.HandleDeviceArrival(new IntPtr(0x1001));
            vm.HandleDeviceArrival(new IntPtr(0x1004));
            Assert.Empty(bt.HidArrivals);

            // Identified Xiaomi remote arrival targets only devA.
            vm.HandleDeviceArrival(new IntPtr(0x1002));
            Assert.Single(bt.HidArrivals);
            Assert.Equal(devA.BluetoothAddress, bt.HidArrivals[0]);

            // Identified Google VID/PID arrival with single configured G9N9N targets devB.
            vm.HandleDeviceArrival(new IntPtr(0x1003));
            Assert.Equal(2, bt.HidArrivals.Count);
            Assert.Equal(devB.BluetoothAddress, bt.HidArrivals[1]);

            vm.HandleSystemResume();
            Assert.Equal(1, bt.SystemResumeCount);

            vm.DevicesVm.RemoveDevice(devA);
            Assert.NotEmpty(bt.TargetUpdates);
            Assert.Equal([devB.BluetoothAddress], bt.TargetUpdates[^1]);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static async Task<RemoteConnectionDisplayState> WaitForStateAsync(
        BluetoothAutoReconnectCoordinator coordinator,
        ulong address,
        RemoteConnectionDisplayState expected,
        int timeoutMs = 2000)
    {
        if (coordinator.GetDeviceState(address) == expected) return expected;
        var tcs = new TaskCompletionSource<RemoteConnectionDisplayState>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(ulong addr, RemoteConnectionDisplayState state)
        {
            if (addr == address && state == expected)
            {
                tcs.TrySetResult(state);
            }
        }

        coordinator.DeviceStateChanged += Handler;
        try
        {
            if (coordinator.GetDeviceState(address) == expected) return expected;
            var completed = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
            return completed == tcs.Task ? await tcs.Task : coordinator.GetDeviceState(address);
        }
        finally
        {
            coordinator.DeviceStateChanged -= Handler;
        }
    }

    [Fact]
    public async Task Coordinator_TransitionsAcrossConnectingConnectedSleepingFailedAndDisconnected()
    {
        const ulong addr = 0xAA0000000011;
        bool ready = false;
        bool osConnected = true;
        bool shouldSucceed = false;
        var observed = new List<RemoteConnectionDisplayState>();

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => ready,
            isDeviceOsConnectedAsync: _ => Task.FromResult(osConnected),
            connectImplAsync: _ =>
            {
                if (shouldSucceed)
                {
                    ready = true;
                    return Task.FromResult(true);
                }
                return Task.FromResult(false);
            },
            delayAsync: (_, _) => Task.CompletedTask);

        coordinator.DeviceStateChanged += (a, state) =>
        {
            if (a == addr) observed.Add(state);
        };
        coordinator.SetTargets([addr]);

        // Explicit connect when OS is offline transitions Connecting -> Sleeping.
        osConnected = false;
        Assert.False(await coordinator.ConnectAsync(addr));
        Assert.Equal(RemoteConnectionDisplayState.Sleeping,
            await WaitForStateAsync(coordinator, addr, RemoteConnectionDisplayState.Sleeping));
        Assert.Contains(RemoteConnectionDisplayState.Connecting, observed);

        // Explicit connect when OS is online but all retries fail transitions to ConnectionFailed.
        osConnected = true;
        Assert.False(await coordinator.ConnectAsync(addr));
        Assert.Equal(RemoteConnectionDisplayState.ConnectionFailed,
            await WaitForStateAsync(coordinator, addr, RemoteConnectionDisplayState.ConnectionFailed));

        // Subsequent successful connect transitions to Connected.
        shouldSucceed = true;
        Assert.True(await coordinator.ConnectAsync(addr));
        Assert.Equal(RemoteConnectionDisplayState.Connected, coordinator.GetDeviceState(addr));

        // User disconnect clears failure/sleeping and transitions to Disconnected.
        ready = false;
        coordinator.MarkUserDisconnected(addr);
        Assert.Equal(RemoteConnectionDisplayState.Disconnected, coordinator.GetDeviceState(addr));

        // OnOsDeviceConnected when device is already ready still emits Connected notification.
        coordinator.SetTargets([]);
        coordinator.SetTargets([addr]);
        observed.Clear();
        ready = true;
        coordinator.OnOsDeviceConnected(addr, "watcher");
        Assert.Equal(RemoteConnectionDisplayState.Connected, coordinator.GetDeviceState(addr));
        Assert.Contains(RemoteConnectionDisplayState.Connected, observed);
    }

    [Fact]
    public void ViewModels_SurfaceFourStateConnectionStatusAndRecoveryGuidance()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-state-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "dev-state",
                Name = "Voice Remote",
                BluetoothAddress = 0xAA0000000022,
                ModelType = RemoteModelType.GoogleG9N9N
            };
            config.Current.Devices.Add(dev);

            var bt = new RecordingBluetoothManager();
            bt.DisplayStates[dev.BluetoothAddress] = RemoteConnectionDisplayState.Sleeping;
            using var vm = new MainViewModel(config, bt);

            // Constructor initializes device card and sidebar state from current manager state.
            Assert.Equal(RemoteConnectionDisplayState.Sleeping, dev.ConnectionDisplayState);
            Assert.Equal("#FFAA33", vm.SidebarConnectionDotColor);

            bt.SetDisplayState(dev.BluetoothAddress, RemoteConnectionDisplayState.Connecting);
            Assert.Equal(RemoteConnectionDisplayState.Connecting, dev.ConnectionDisplayState);
            Assert.Equal("#88CCFF", vm.SidebarConnectionDotColor);
            Assert.Equal(RemoteConnectionDisplayState.Connecting, vm.GeneralVm.AggregateRemoteState);
            Assert.False(dev.ShowConnectionFailedGuidance);

            bt.SetDisplayState(dev.BluetoothAddress, RemoteConnectionDisplayState.Sleeping);
            Assert.Equal(RemoteConnectionDisplayState.Sleeping, dev.ConnectionDisplayState);
            Assert.Equal("#FFAA33", vm.SidebarConnectionDotColor);
            Assert.Equal(RemoteConnectionDisplayState.Sleeping, vm.GeneralVm.AggregateRemoteState);
            Assert.False(dev.ShowConnectionFailedGuidance);

            bt.SetDisplayState(dev.BluetoothAddress, RemoteConnectionDisplayState.ConnectionFailed);
            Assert.Equal(RemoteConnectionDisplayState.ConnectionFailed, dev.ConnectionDisplayState);
            Assert.Equal("#FF6666", vm.SidebarConnectionDotColor);
            Assert.Equal(RemoteConnectionDisplayState.ConnectionFailed, vm.GeneralVm.AggregateRemoteState);
            Assert.True(dev.ShowConnectionFailedGuidance);
            Assert.False(dev.ShowWaitingForWakeGuidance);

            bt.SetDisplayState(dev.BluetoothAddress, RemoteConnectionDisplayState.WaitingForWake);
            Assert.Equal(RemoteConnectionDisplayState.WaitingForWake, dev.ConnectionDisplayState);
            Assert.Equal("#FFAA33", vm.SidebarConnectionDotColor);
            Assert.Equal(RemoteConnectionDisplayState.WaitingForWake, vm.GeneralVm.AggregateRemoteState);
            Assert.False(dev.ShowConnectionFailedGuidance);
            Assert.True(dev.ShowWaitingForWakeGuidance);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task Coordinator_SilentAutoRetryExhaustionTransitionsToWaitingForWakeUntilActivityObserved()
    {
        const ulong addr = 0xAA0000000033;
        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => false,
            isDeviceOsConnectedAsync: _ => Task.FromResult(true),
            connectImplAsync: _ => Task.FromResult(false),
            delayAsync: (_, _) => Task.CompletedTask);

        coordinator.SetTargets([addr]);

        // Silent automatic reconnect before any button/voice activity exhausts into WaitingForWake.
        coordinator.OnOsDeviceConnected(addr, "watcher");
        Assert.Equal(RemoteConnectionDisplayState.WaitingForWake,
            await WaitForStateAsync(coordinator, addr, RemoteConnectionDisplayState.WaitingForWake));

        // Observing remote activity clears WaitingForWake and makes subsequent failures surface ConnectionFailed.
        coordinator.NotifyRemoteActivity(addr);
        Assert.Equal(RemoteConnectionDisplayState.Disconnected, coordinator.GetDeviceState(addr));

        coordinator.OnOsDeviceConnected(addr, "watcher");
        Assert.Equal(RemoteConnectionDisplayState.ConnectionFailed,
            await WaitForStateAsync(coordinator, addr, RemoteConnectionDisplayState.ConnectionFailed));

        // System resume resets prior session activity so post-resume silent exhaustion shows WaitingForWake again.
        coordinator.NotifySystemResume();
        Assert.Equal(RemoteConnectionDisplayState.WaitingForWake,
            await WaitForStateAsync(coordinator, addr, RemoteConnectionDisplayState.WaitingForWake));
    }

    [Fact]
    public async Task Coordinator_InvalidatedConnectOnRemove_AndPendingOsCheckInterruption_DoNotStickOrReportFailure()
    {
        // 1. Removing a target while an explicit ConnectAsync is in flight stays Disconnected after the invalidated attempt fails.
        const ulong addr1 = 0xAA0000000044;
        var firstConnectGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => false,
            isDeviceOsConnectedAsync: _ => Task.FromResult(true),
            connectImplAsync: _ => firstConnectGate.Task,
            delayAsync: (_, _) => Task.CompletedTask))
        {
            coordinator.SetTargets([addr1]);
            var connectTask = coordinator.ConnectAsync(addr1);
            Assert.Equal(RemoteConnectionDisplayState.Connecting, coordinator.GetDeviceState(addr1));

            coordinator.RemoveTarget(addr1);
            Assert.Equal(RemoteConnectionDisplayState.Disconnected, coordinator.GetDeviceState(addr1));

            firstConnectGate.SetResult(false);
            Assert.False(await connectTask);
            Assert.Equal(RemoteConnectionDisplayState.Disconnected, coordinator.GetDeviceState(addr1));
        }

        // 2. MarkUserDisconnected during a pending post-failure OS check clears Connecting immediately and stays Disconnected.
        const ulong addr2 = 0xAA0000000055;
        var osCheckEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var osCheckGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => false,
            isDeviceOsConnectedAsync: async _ =>
            {
                osCheckEntered.TrySetResult(true);
                return await osCheckGate.Task;
            },
            connectImplAsync: _ => Task.FromResult(false),
            delayAsync: (_, _) => Task.CompletedTask))
        {
            coordinator.SetTargets([addr2]);
            var connectTask = coordinator.ConnectAsync(addr2);
            await osCheckEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(RemoteConnectionDisplayState.Connecting, coordinator.GetDeviceState(addr2));

            coordinator.MarkUserDisconnected(addr2);
            Assert.Equal(RemoteConnectionDisplayState.Disconnected, coordinator.GetDeviceState(addr2));

            osCheckGate.SetResult(true);
            Assert.False(await connectTask);
            await Task.Delay(30);
            Assert.Equal(RemoteConnectionDisplayState.Disconnected, coordinator.GetDeviceState(addr2));
        }

        // 3. NotifySystemResume clears stale ConnectionFailed when the remote is offline after resume.
        const ulong addr3 = 0xAA0000000066;
        bool osConnected3 = true;
        using (var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => false,
            isDeviceOsConnectedAsync: _ => Task.FromResult(osConnected3),
            connectImplAsync: _ => Task.FromResult(false),
            delayAsync: (_, _) => Task.CompletedTask))
        {
            coordinator.SetTargets([addr3]);
            Assert.False(await coordinator.ConnectAsync(addr3));
            Assert.Equal(RemoteConnectionDisplayState.ConnectionFailed,
                await WaitForStateAsync(coordinator, addr3, RemoteConnectionDisplayState.ConnectionFailed));

            osConnected3 = false;
            coordinator.NotifySystemResume();
            Assert.Equal(RemoteConnectionDisplayState.Disconnected, coordinator.GetDeviceState(addr3));
            await Task.Delay(50);
            Assert.Equal(RemoteConnectionDisplayState.Disconnected, coordinator.GetDeviceState(addr3));
        }
    }

    [Fact]
    public async Task OnOsDeviceConnected_BurstDuringPendingRetry_DoesNotCancelOrResetRetryBackoff()
    {
        const ulong addr = 0xAA0000000077;
        int attempts = 0;
        var recordedDelays = new ConcurrentQueue<int>();
        var firstRetryEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstRetryGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => false,
            isDeviceOsConnectedAsync: _ => Task.FromResult(true),
            connectImplAsync: _ =>
            {
                Interlocked.Increment(ref attempts);
                return Task.FromResult(false);
            },
            delayAsync: async (ms, ct) =>
            {
                recordedDelays.Enqueue(ms);
                if (ms == BluetoothAutoReconnectCoordinator.RetryDelaysMs[0])
                {
                    firstRetryEntered.TrySetResult(true);
                    await firstRetryGate.Task.WaitAsync(ct);
                }
                else
                {
                    await Task.Delay(1, ct);
                }
            });

        coordinator.SetTargets([addr]);
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        await firstRetryEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // Rapid AEP bursts while retry backoff is active must not cancel the timer or trigger immediate reconnects.
        for (int i = 0; i < 5; i++)
        {
            coordinator.OnOsDeviceConnected(addr, "aep_updated");
        }
        await Task.Delay(30);
        Assert.Equal(1, Volatile.Read(ref attempts));

        firstRetryGate.SetResult(true);
        await WaitUntilAsync(() => Volatile.Read(ref attempts) == 4);
        Assert.Equal(BluetoothAutoReconnectCoordinator.RetryDelaysMs, recordedDelays.ToArray());
    }

    [Fact]
    public async Task OnOsDeviceConnected_RepeatedUnreadyFailures_EnforceProgressiveAepCooldownAndCoalesceBursts()
    {
        const ulong addr = 0xAA0000000088;
        int attempts = 0;
        long clockMs = 10000;
        bool osConnected = false;
        int delayCallIndex = 0;
        var recordedDelays = new ConcurrentQueue<int>();
        var cooldown1Entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cooldown1Gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cooldown2Entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cooldown2Gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => false,
            isDeviceOsConnectedAsync: _ => Task.FromResult(Volatile.Read(ref osConnected)),
            connectImplAsync: _ =>
            {
                Interlocked.Increment(ref attempts);
                return Task.FromResult(false);
            },
            delayAsync: async (ms, ct) =>
            {
                recordedDelays.Enqueue(ms);
                int call = Interlocked.Increment(ref delayCallIndex);
                if (call == 1)
                {
                    cooldown1Entered.TrySetResult(true);
                    await cooldown1Gate.Task.WaitAsync(ct);
                }
                else if (call == 2)
                {
                    cooldown2Entered.TrySetResult(true);
                    await cooldown2Gate.Task.WaitAsync(ct);
                }
            },
            nowMs: () => Volatile.Read(ref clockMs));

        coordinator.SetTargets([addr]);

        // Initial AEP trigger fails and OS drops back offline before retry check -> first cooldown window (2000ms).
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        Assert.Equal(RemoteConnectionDisplayState.Sleeping,
            await WaitForStateAsync(coordinator, addr, RemoteConnectionDisplayState.Sleeping));
        Assert.Equal(1, Volatile.Read(ref attempts));

        // 100ms later, AEP bursts fire repeatedly -> coalesced into a single remaining-cooldown probe (1900ms).
        Volatile.Write(ref clockMs, 10100);
        Volatile.Write(ref osConnected, true);
        for (int i = 0; i < 5; i++)
        {
            coordinator.OnOsDeviceConnected(addr, "aep_updated");
        }
        await cooldown1Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(30);
        Assert.Equal(1, Volatile.Read(ref attempts));
        Assert.Single(recordedDelays);

        // Cooldown expires -> executes a single capped probe (no 3-retry burst) and escalates cooldown to 5000ms.
        Volatile.Write(ref clockMs, 12000);
        cooldown1Gate.SetResult(true);
        Assert.Equal(RemoteConnectionDisplayState.WaitingForWake,
            await WaitForStateAsync(coordinator, addr, RemoteConnectionDisplayState.WaitingForWake));
        await Task.Delay(30);
        Assert.Equal(2, Volatile.Read(ref attempts));

        // Next AEP trigger 200ms later waits the remaining 4800ms before firing attempt #3.
        Volatile.Write(ref clockMs, 12200);
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        await cooldown2Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Volatile.Write(ref clockMs, 17000);
        cooldown2Gate.SetResult(true);
        await WaitUntilAsync(() => Volatile.Read(ref attempts) == 3);

        Assert.Equal([1900, 4800], recordedDelays.ToArray());
    }

    [Fact]
    public async Task ShortLivedConnectionFlap_AdvancesCooldown_WhileStableConnectionResetsIt()
    {
        const ulong addr = 0xAA0000000099;
        int attempts = 0;
        int connectedNotifications = 0;
        long clockMs = 10000;
        bool ready = false;
        int delayCallIndex = 0;
        var recordedDelays = new ConcurrentQueue<int>();
        var probe1Entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe1Gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe2Entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe2Gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => Volatile.Read(ref ready),
            isDeviceOsConnectedAsync: _ => Task.FromResult(true),
            connectImplAsync: _ =>
            {
                Interlocked.Increment(ref attempts);
                Volatile.Write(ref ready, true);
                return Task.FromResult(true);
            },
            delayAsync: async (ms, ct) =>
            {
                recordedDelays.Enqueue(ms);
                int call = Interlocked.Increment(ref delayCallIndex);
                if (call == 1)
                {
                    probe1Entered.TrySetResult(true);
                    await probe1Gate.Task.WaitAsync(ct);
                }
                else if (call == 2)
                {
                    probe2Entered.TrySetResult(true);
                    await probe2Gate.Task.WaitAsync(ct);
                }
            },
            nowMs: () => Volatile.Read(ref clockMs));

        coordinator.DeviceStateChanged += (a, state) =>
        {
            if (a == addr && state == RemoteConnectionDisplayState.Connected)
            {
                Interlocked.Increment(ref connectedNotifications);
            }
        };
        coordinator.SetTargets([addr]);

        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        await WaitUntilAsync(() => Volatile.Read(ref connectedNotifications) == 1);

        // Connection drops after only 84ms (< StableConnectionDurationMs) -> escalates probe delay to 2000ms.
        Volatile.Write(ref clockMs, 10084);
        Volatile.Write(ref ready, false);
        coordinator.OnConnectionStatusChanged(addr, false);
        await probe1Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // AEP burst during flap cooldown is coalesced and does not bypass the scheduled probe.
        Volatile.Write(ref clockMs, 10200);
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        await Task.Delay(30);
        Assert.Equal(1, Volatile.Read(ref attempts));

        Volatile.Write(ref clockMs, 12084);
        probe1Gate.SetResult(true);
        await WaitUntilAsync(() => Volatile.Read(ref connectedNotifications) == 2);

        // Connection remains stable for >= StableConnectionDurationMs -> resets cooldown back to default 1500ms probe.
        Volatile.Write(ref clockMs, 25000);
        Volatile.Write(ref ready, false);
        coordinator.OnConnectionStatusChanged(addr, false);
        await probe2Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        probe2Gate.SetResult(true);
        await WaitUntilAsync(() => Volatile.Read(ref connectedNotifications) == 3);

        Assert.Equal(
            [BluetoothAutoReconnectCoordinator.AepCooldownDelaysMs[0], BluetoothAutoReconnectCoordinator.DisconnectProbeDelayMs],
            recordedDelays.ToArray());
    }

    [Fact]
    public async Task ExplicitConnect_AndRemoteActivity_ClearAepCooldown()
    {
        const ulong addr = 0xAA00000000AA;
        int attempts = 0;
        long clockMs = 10000;
        bool osConnected = false;
        var cooldownEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cooldownGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => false,
            isDeviceOsConnectedAsync: _ => Task.FromResult(Volatile.Read(ref osConnected)),
            connectImplAsync: _ =>
            {
                Interlocked.Increment(ref attempts);
                return Task.FromResult(false);
            },
            delayAsync: async (_, ct) =>
            {
                cooldownEntered.TrySetResult(true);
                await cooldownGate.Task.WaitAsync(ct);
            },
            nowMs: () => Volatile.Read(ref clockMs));

        coordinator.SetTargets([addr]);

        // Initial auto-reconnect failure starts a 2000ms AEP cooldown.
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        Assert.Equal(RemoteConnectionDisplayState.Sleeping,
            await WaitForStateAsync(coordinator, addr, RemoteConnectionDisplayState.Sleeping));

        Volatile.Write(ref clockMs, 10100);
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        await cooldownEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, Volatile.Read(ref attempts));

        // Observing remote activity cancels the cooldown so the next AEP online event connects immediately.
        coordinator.NotifyRemoteActivity(addr);
        Volatile.Write(ref clockMs, 10200);
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        await WaitUntilAsync(() => Volatile.Read(ref attempts) == 2);
        Assert.Equal(RemoteConnectionDisplayState.Sleeping,
            await WaitForStateAsync(coordinator, addr, RemoteConnectionDisplayState.Sleeping));

        // Explicit ConnectAsync against a sleeping remote runs immediately and does not penalize the subsequent wake.
        Volatile.Write(ref clockMs, 10300);
        Assert.False(await coordinator.ConnectAsync(addr));
        Assert.Equal(3, Volatile.Read(ref attempts));
        Assert.Equal(RemoteConnectionDisplayState.Sleeping,
            await WaitForStateAsync(coordinator, addr, RemoteConnectionDisplayState.Sleeping));

        Volatile.Write(ref clockMs, 10400);
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        await WaitUntilAsync(() => Volatile.Read(ref attempts) == 4);
    }

    [Fact]
    public async Task OnOsDeviceConnected_DuringPendingOsCheck_DoesNotCancelScheduledRetry()
    {
        const ulong addr = 0xAA00000000BB;
        int attempts = 0;
        int osCheckCalls = 0;
        var recordedDelays = new ConcurrentQueue<int>();
        var firstOsCheckEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstOsCheckGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => false,
            isDeviceOsConnectedAsync: async _ =>
            {
                if (Interlocked.Increment(ref osCheckCalls) == 1)
                {
                    firstOsCheckEntered.TrySetResult(true);
                    return await firstOsCheckGate.Task;
                }
                return true;
            },
            connectImplAsync: _ =>
            {
                Interlocked.Increment(ref attempts);
                return Task.FromResult(false);
            },
            delayAsync: (ms, ct) =>
            {
                recordedDelays.Enqueue(ms);
                return Task.Delay(1, ct);
            });

        coordinator.SetTargets([addr]);
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        await firstOsCheckEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // Ignored AEP bursts during an in-flight OS check must not bump OsStateVersion and drop the retry.
        for (int i = 0; i < 3; i++)
        {
            coordinator.OnOsDeviceConnected(addr, "aep_updated");
        }

        firstOsCheckGate.SetResult(true);
        await WaitUntilAsync(() => Volatile.Read(ref attempts) == 4);
        Assert.Equal(BluetoothAutoReconnectCoordinator.RetryDelaysMs, recordedDelays.ToArray());
    }

    [Fact]
    public async Task MidHandshakeFlap_DoesNotDoubleCountFailureCooldown()
    {
        const ulong addr = 0xAA00000000CC;
        int attempts = 0;
        long clockMs = 10000;
        bool osConnected = false;
        var connectEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var connectGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cooldownEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var recordedDelays = new ConcurrentQueue<int>();

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => false,
            isDeviceOsConnectedAsync: _ => Task.FromResult(Volatile.Read(ref osConnected)),
            connectImplAsync: async _ =>
            {
                int n = Interlocked.Increment(ref attempts);
                if (n == 1)
                {
                    connectEntered.TrySetResult(true);
                    return await connectGate.Task;
                }
                return false;
            },
            delayAsync: (ms, ct) =>
            {
                recordedDelays.Enqueue(ms);
                cooldownEntered.TrySetResult(true);
                return Task.Delay(Timeout.InfiniteTimeSpan, ct);
            },
            nowMs: () => Volatile.Read(ref clockMs));

        coordinator.SetTargets([addr]);
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        await connectEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // WinRT reports connected=True then connected=False 84ms later while ConnectAsync is still in flight.
        Volatile.Write(ref clockMs, 10050);
        coordinator.OnConnectionStatusChanged(addr, true);
        Volatile.Write(ref clockMs, 10134);
        coordinator.OnConnectionStatusChanged(addr, false);

        connectGate.SetResult(false);
        Assert.Equal(RemoteConnectionDisplayState.Sleeping,
            await WaitForStateAsync(coordinator, addr, RemoteConnectionDisplayState.Sleeping));

        // Cooldown must use tier 1 (2000ms from 10134 => 1934ms remaining at 10200), not tier 2 (5000ms).
        Volatile.Write(ref clockMs, 10200);
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        await cooldownEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.Equal([1934], recordedDelays.ToArray());
    }

    [Fact]
    public async Task OnOsDeviceConnected_DuringAepCooldownOsCheck_DoesNotBypassProbeOrDuplicateConnect()
    {
        const ulong addr = 0xAA00000000DD;
        int attempts = 0;
        int osCheckCalls = 0;
        long clockMs = 10000;
        var cooldownEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cooldownGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondOsCheckEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondOsCheckGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => false,
            isDeviceOsConnectedAsync: async _ =>
            {
                int call = Interlocked.Increment(ref osCheckCalls);
                if (call == 2)
                {
                    secondOsCheckEntered.TrySetResult(true);
                    return await secondOsCheckGate.Task;
                }
                return false;
            },
            connectImplAsync: _ =>
            {
                Interlocked.Increment(ref attempts);
                return Task.FromResult(false);
            },
            delayAsync: async (_, ct) =>
            {
                cooldownEntered.TrySetResult(true);
                await cooldownGate.Task.WaitAsync(ct);
            },
            nowMs: () => Volatile.Read(ref clockMs));

        coordinator.SetTargets([addr]);

        // Initial AEP failure enters cooldown (2000ms) and transitions to Sleeping.
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        Assert.Equal(RemoteConnectionDisplayState.Sleeping,
            await WaitForStateAsync(coordinator, addr, RemoteConnectionDisplayState.Sleeping));
        Assert.Equal(1, Volatile.Read(ref attempts));

        // Burst schedules cooldown probe (1900ms remaining).
        Volatile.Write(ref clockMs, 10100);
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        await cooldownEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // Release cooldown probe at 12000 and hold inside aep_cooldown OS check.
        Volatile.Write(ref clockMs, 12000);
        cooldownGate.SetResult(true);
        await secondOsCheckEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // Concurrent AEP bursts during the aep_cooldown OS check must be ignored.
        for (int i = 0; i < 3; i++)
        {
            coordinator.OnOsDeviceConnected(addr, "aep_updated");
        }
        await Task.Delay(30);
        Assert.Equal(1, Volatile.Read(ref attempts));

        secondOsCheckGate.SetResult(false);
        Assert.Equal(RemoteConnectionDisplayState.Sleeping,
            await WaitForStateAsync(coordinator, addr, RemoteConnectionDisplayState.Sleeping));
        Assert.Equal(1, Volatile.Read(ref attempts));
    }

    [Fact]
    public async Task OnConnectionStatusChanged_DisconnectedWhileRetryPending_CancelsStaleRetryTimer()
    {
        const ulong addr = 0xAA00000000EE;
        int attempts = 0;
        long clockMs = 10000;
        bool ready = false;
        bool retryCanceled = false;
        int delayCall = 0;
        var recordedDelays = new ConcurrentQueue<int>();
        var retryEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var retryGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probeGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => Volatile.Read(ref ready),
            isDeviceOsConnectedAsync: _ => Task.FromResult(true),
            connectImplAsync: _ =>
            {
                int n = Interlocked.Increment(ref attempts);
                if (n == 2)
                {
                    Volatile.Write(ref ready, true);
                    return Task.FromResult(true);
                }
                return Task.FromResult(false);
            },
            delayAsync: async (ms, ct) =>
            {
                recordedDelays.Enqueue(ms);
                int call = Interlocked.Increment(ref delayCall);
                if (call == 1)
                {
                    retryEntered.TrySetResult(true);
                    try
                    {
                        await retryGate.Task.WaitAsync(ct);
                    }
                    catch (OperationCanceledException)
                    {
                        Volatile.Write(ref retryCanceled, true);
                        throw;
                    }
                }
                else if (call == 2)
                {
                    probeEntered.TrySetResult(true);
                    await probeGate.Task.WaitAsync(ct);
                }
            },
            nowMs: () => Volatile.Read(ref clockMs));

        coordinator.SetTargets([addr]);
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        await retryEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1, Volatile.Read(ref attempts));

        // Disconnecting while the retry timer is pending must cancel the stale retry timer and schedule a cooldown-scaled disconnect probe.
        coordinator.OnConnectionStatusChanged(addr, false);
        await WaitUntilAsync(() => Volatile.Read(ref retryCanceled));
        await probeEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // Release both gates; only the disconnect probe should trigger attempt #2.
        retryGate.SetResult(true);
        await Task.Delay(30);
        Assert.Equal(1, Volatile.Read(ref attempts));

        Volatile.Write(ref clockMs, 12000);
        probeGate.SetResult(true);
        await WaitUntilAsync(() => Volatile.Read(ref attempts) == 2);
        Assert.Equal(
            [BluetoothAutoReconnectCoordinator.RetryDelaysMs[0], BluetoothAutoReconnectCoordinator.AepCooldownDelaysMs[0]],
            recordedDelays.ToArray());
    }

    [Fact]
    public async Task OnOsDeviceDisconnected_AfterStableConnection_ResetsPriorFailureCooldown()
    {
        const ulong addr = 0xAA00000000FF;
        int attempts = 0;
        long clockMs = 10000;
        bool osConnected = false;
        bool ready = false;
        bool failAll = false;
        int cooldownCallCount = 0;
        var recordedRetryDelays = new ConcurrentQueue<int>();
        var cooldownEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cooldownGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var coordinator = new BluetoothAutoReconnectCoordinator(
            isDeviceReady: _ => Volatile.Read(ref ready),
            isDeviceOsConnectedAsync: _ => Task.FromResult(Volatile.Read(ref osConnected)),
            connectImplAsync: _ =>
            {
                int n = Interlocked.Increment(ref attempts);
                if (!Volatile.Read(ref failAll) && n == 2)
                {
                    Volatile.Write(ref ready, true);
                    return Task.FromResult(true);
                }
                return Task.FromResult(false);
            },
            delayAsync: async (ms, ct) =>
            {
                if (!Volatile.Read(ref failAll))
                {
                    if (Interlocked.Increment(ref cooldownCallCount) == 1)
                    {
                        cooldownEntered.TrySetResult(true);
                        await cooldownGate.Task.WaitAsync(ct);
                    }
                    return;
                }
                recordedRetryDelays.Enqueue(ms);
                await Task.Delay(1, ct);
            },
            nowMs: () => Volatile.Read(ref clockMs));

        coordinator.SetTargets([addr]);

        // Initial unready failure sets ConsecutiveUnreadyFailures = 1 and enters Sleeping.
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        Assert.Equal(RemoteConnectionDisplayState.Sleeping,
            await WaitForStateAsync(coordinator, addr, RemoteConnectionDisplayState.Sleeping));
        Assert.Equal(1, Volatile.Read(ref attempts));

        // Recover via cooldown probe at 12000ms (Connected, LastConnectedAtMs = 12000).
        Volatile.Write(ref clockMs, 10100);
        Volatile.Write(ref osConnected, true);
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        await cooldownEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        Volatile.Write(ref clockMs, 12000);
        cooldownGate.SetResult(true);
        Assert.Equal(RemoteConnectionDisplayState.Connected,
            await WaitForStateAsync(coordinator, addr, RemoteConnectionDisplayState.Connected));
        Assert.Equal(2, Volatile.Read(ref attempts));

        // OS disconnect arrives after >= StableConnectionDurationMs without OnConnectionStatusChanged(false).
        Volatile.Write(ref clockMs, 25000);
        Volatile.Write(ref ready, false);
        coordinator.OnOsDeviceDisconnected(addr);

        // Next wake should run immediately with a full 3-retry budget (attempts 3..6), not capped to 1 attempt.
        Volatile.Write(ref failAll, true);
        Volatile.Write(ref clockMs, 25100);
        Volatile.Write(ref osConnected, true);
        coordinator.OnOsDeviceConnected(addr, "aep_updated");
        await WaitUntilAsync(() => Volatile.Read(ref attempts) == 6);
        Assert.Equal(BluetoothAutoReconnectCoordinator.RetryDelaysMs, recordedRetryDelays.ToArray());
    }

    [Fact]
    public async Task RapidConcurrentResumeAndOsEvents_DoNotEmitUnobservedObjectDisposedExceptions()
    {
        const ulong addr = 0x4754514C6FCC;
        var unobserved = new ConcurrentQueue<Exception>();
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            unobserved.Enqueue(e.Exception);
            e.SetObserved();
        }

        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            long clockMs = 10000;
            var coordinator = new BluetoothAutoReconnectCoordinator(
                isDeviceReady: _ => false,
                isDeviceOsConnectedAsync: _ => Task.FromResult(false),
                connectImplAsync: _ => Task.FromResult(false),
                delayAsync: (ms, ct) => Task.Delay(Math.Min(ms, 25), ct),
                nowMs: () => Volatile.Read(ref clockMs));

            try
            {
                coordinator.SetTargets([addr]);

                var workers = Enumerable.Range(0, 6).Select(worker => Task.Run(() =>
                {
                    for (int i = 0; i < 40; i++)
                    {
                        Volatile.Write(ref clockMs, 10000 + (worker * 10) + i);
                        switch ((worker + i) % 4)
                        {
                            case 0:
                                coordinator.NotifySystemResume();
                                break;
                            case 1:
                                coordinator.OnOsDeviceConnected(addr, "aep_updated");
                                break;
                            case 2:
                                coordinator.OnConnectionStatusChanged(addr, (i & 1) == 0);
                                break;
                            default:
                                coordinator.NotifyHidDeviceArrival(addr);
                                break;
                        }

                        if (worker == 0 && i == 20)
                        {
                            coordinator.Dispose();
                        }
                    }
                })).ToArray();

                await Task.WhenAll(workers);
            }
            finally
            {
                coordinator.Dispose();
            }

            // Second pass: immediately dispose right after rapid scheduling while delay tasks start up.
            for (int round = 0; round < 10; round++)
            {
                var rapidCoordinator = new BluetoothAutoReconnectCoordinator(
                    isDeviceReady: _ => false,
                    isDeviceOsConnectedAsync: _ => Task.FromResult(false),
                    connectImplAsync: _ => Task.FromResult(false),
                    delayAsync: (ms, ct) => Task.Delay(Math.Min(ms, 25), ct),
                    nowMs: () => Volatile.Read(ref clockMs));
                rapidCoordinator.SetTargets([addr]);
                rapidCoordinator.NotifySystemResume();
                rapidCoordinator.OnOsDeviceConnected(addr, "aep_updated");
                rapidCoordinator.OnConnectionStatusChanged(addr, false);
                rapidCoordinator.NotifyHidDeviceArrival(addr);
                rapidCoordinator.Dispose();
            }

            await Task.Delay(100);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            Assert.Empty(unobserved);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }
    }

    [Fact]
    public void MainViewModel_HandleSystemResume_CoalescesDuplicatesWithinWindow()
    {
        string path = Path.Combine(Path.GetTempPath(), $"bt-resume-coalesce-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new RecordingBluetoothManager();
            long tickMs = 5000;
            using var vm = new MainViewModel(config, bt)
            {
                GetTickCount64ForTest = () => tickMs
            };

            vm.HandleSystemResume();
            Assert.Equal(1, bt.SystemResumeCount);

            tickMs += MainViewModel.SystemResumeCoalesceWindowMs - 1;
            vm.HandleSystemResume();
            Assert.Equal(1, bt.SystemResumeCount);

            tickMs += 1;
            vm.HandleSystemResume();
            Assert.Equal(2, bt.SystemResumeCount);

            // A new suspend resets the coalescing window so a quick follow-up wake still runs.
            tickMs += 100;
            vm.HandleSystemSuspend();
            vm.HandleSystemResume();
            Assert.Equal(3, bt.SystemResumeCount);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
