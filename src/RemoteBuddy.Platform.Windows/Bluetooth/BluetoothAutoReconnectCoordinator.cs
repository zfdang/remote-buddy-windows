// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Platform.Windows.Bluetooth;

/// <summary>
/// Coordinates event-driven automatic reconnection, single-flight deduplication,
/// user-disconnect suppression, and bounded retries for paired BLE remotes.
/// </summary>
internal sealed class BluetoothAutoReconnectCoordinator : IDisposable
{
    internal static readonly int[] RetryDelaysMs = [1000, 2000, 4000];
    internal static readonly int[] AepCooldownDelaysMs = [2000, 5000, 10000, 20000, 30000, 60000];
    internal static readonly int[] ResumeSweepDelaysMs = [1200, 3500];
    internal const int DisconnectProbeDelayMs = 1500;
    internal const int StableConnectionDurationMs = 10000;
    internal const int HidArrivalDebounceMs = 500;
    internal const int HidArrivalMinIntervalMs = 1000;

    private sealed class TargetState
    {
        public bool IsTarget;
        public bool SuppressedByUser;
        public bool LastFailureOccurred;
        public bool IsSleeping;
        public bool WaitingForWake;
        public bool CanWaitForWake;
        public bool HasObservedActivity;
        public long PendingOsCheckId;
        public RemoteConnectionDisplayState LastNotifiedState;
        public int RetryAttempt;
        public int ConsecutiveUnreadyFailures;
        public int LastLoggedThrottleFailures;
        public long NextAutoConnectAllowedAtMs;
        public long? LastConnectedAtMs;
        public long OperationVersion;
        public long OsStateVersion;
        public Task<bool>? InFlightConnect;
        public bool InFlightInvalidated;
        public CancellationTokenSource? RetryCts;
        public CancellationTokenSource? DisconnectProbeCts;
        public CancellationTokenSource? AepCooldownCts;
    }

    private readonly Func<ulong, bool> _isDeviceReady;
    private readonly Func<ulong, Task<bool>> _isDeviceOsConnectedAsync;
    private readonly Func<ulong, Task<bool>> _connectImplAsync;
    private readonly Func<int, CancellationToken, Task> _delayAsync;
    private readonly Func<long> _nowMs;
    private readonly object _lock = new();
    private readonly Dictionary<ulong, TargetState> _targets = new();
    private readonly HashSet<ulong> _pendingHidArrivalAddresses = [];
    private bool _pendingHidArrivalAll;
    private long _nextOperationVersion;
    private long _nextOsCheckId;
    private CancellationTokenSource? _resumeSweepCts;
    private CancellationTokenSource? _hidArrivalCts;
    private long _lastHidArrivalProbeMs;
    private bool _disposed;

    public event Action<ulong, RemoteConnectionDisplayState>? DeviceStateChanged;

    public BluetoothAutoReconnectCoordinator(
        Func<ulong, bool> isDeviceReady,
        Func<ulong, Task<bool>> isDeviceOsConnectedAsync,
        Func<ulong, Task<bool>> connectImplAsync,
        Func<int, CancellationToken, Task>? delayAsync = null,
        Func<long>? nowMs = null)
    {
        _isDeviceReady = isDeviceReady;
        _isDeviceOsConnectedAsync = isDeviceOsConnectedAsync;
        _connectImplAsync = connectImplAsync;
        _delayAsync = delayAsync ?? Task.Delay;
        _nowMs = nowMs ?? (() => Environment.TickCount64);
    }

    public bool HasTargets
    {
        get
        {
            lock (_lock)
            {
                return _targets.Values.Any(t => t.IsTarget);
            }
        }
    }

    public RemoteConnectionDisplayState GetDeviceState(ulong address)
    {
        if (address == 0) return RemoteConnectionDisplayState.Disconnected;
        lock (_lock)
        {
            return ComputeDeviceStateLocked(address, _targets.GetValueOrDefault(address));
        }
    }

    private RemoteConnectionDisplayState ComputeDeviceStateLocked(ulong address, TargetState? state)
    {
        if (_isDeviceReady(address)) return RemoteConnectionDisplayState.Connected;
        if (state == null || state.SuppressedByUser) return RemoteConnectionDisplayState.Disconnected;
        if (state.InFlightConnect is { IsCompleted: false } && !state.InFlightInvalidated)
        {
            return RemoteConnectionDisplayState.Connecting;
        }
        if (!state.IsTarget)
        {
            return state.LastFailureOccurred
                ? RemoteConnectionDisplayState.ConnectionFailed
                : RemoteConnectionDisplayState.Disconnected;
        }
        if (state.PendingOsCheckId != 0 ||
            state.RetryCts != null ||
            state.DisconnectProbeCts != null)
        {
            return RemoteConnectionDisplayState.Connecting;
        }
        if (state.LastFailureOccurred) return RemoteConnectionDisplayState.ConnectionFailed;
        if (state.WaitingForWake) return RemoteConnectionDisplayState.WaitingForWake;
        if (state.IsSleeping) return RemoteConnectionDisplayState.Sleeping;
        return RemoteConnectionDisplayState.Disconnected;
    }

    private void RecordStateChangeLocked(
        ulong address,
        TargetState state,
        List<(ulong Address, RemoteConnectionDisplayState State)> notifications)
    {
        var next = ComputeDeviceStateLocked(address, state);
        if (state.LastNotifiedState != next)
        {
            state.LastNotifiedState = next;
            notifications.Add((address, next));
        }
    }

    private void NotifyStateChanges(List<(ulong Address, RemoteConnectionDisplayState State)> notifications)
    {
        foreach (var (address, state) in notifications)
        {
            DeviceStateChanged?.Invoke(address, state);
        }
    }

    public void SetTargets(IEnumerable<ulong> addresses)
    {
        var desired = addresses.Where(addr => addr != 0).ToHashSet();
        var toCancel = new List<CancellationTokenSource?>();
        var notifications = new List<(ulong Address, RemoteConnectionDisplayState State)>();

        lock (_lock)
        {
            if (_disposed) return;

            foreach (var (addr, state) in _targets.ToArray())
            {
                if (!desired.Contains(addr))
                {
                    state.IsTarget = false;
                    state.LastFailureOccurred = false;
                    state.IsSleeping = false;
                    state.WaitingForWake = false;
                    state.CanWaitForWake = false;
                    state.HasObservedActivity = false;
                    state.PendingOsCheckId = 0;
                    state.ConsecutiveUnreadyFailures = 0;
                    state.LastLoggedThrottleFailures = 0;
                    state.NextAutoConnectAllowedAtMs = 0;
                    state.LastConnectedAtMs = null;
                    state.OperationVersion = ++_nextOperationVersion;
                    state.OsStateVersion++;
                    _pendingHidArrivalAddresses.Remove(addr);
                    toCancel.Add(DetachCts(ref state.RetryCts));
                    toCancel.Add(DetachCts(ref state.DisconnectProbeCts));
                    toCancel.Add(DetachCts(ref state.AepCooldownCts));
                    RecordStateChangeLocked(addr, state, notifications);
                    if (state.InFlightConnect == null)
                    {
                        _targets.Remove(addr);
                    }
                }
            }

            foreach (ulong addr in desired)
            {
                if (!_targets.TryGetValue(addr, out var state))
                {
                    state = new TargetState();
                    _targets[addr] = state;
                }
                state.IsTarget = true;
                RecordStateChangeLocked(addr, state, notifications);
            }
        }

        CancelAndDisposeAll(toCancel);
        NotifyStateChanges(notifications);
    }

    public void MarkUserDisconnected(ulong address)
    {
        if (address == 0) return;
        CancellationTokenSource? retryCts = null;
        CancellationTokenSource? probeCts = null;
        CancellationTokenSource? cooldownCts = null;
        var notifications = new List<(ulong Address, RemoteConnectionDisplayState State)>();

        lock (_lock)
        {
            if (_disposed) return;
            if (!_targets.TryGetValue(address, out var state))
            {
                state = new TargetState();
                _targets[address] = state;
            }

            state.SuppressedByUser = true;
            state.LastFailureOccurred = false;
            state.IsSleeping = false;
            state.WaitingForWake = false;
            state.CanWaitForWake = false;
            state.HasObservedActivity = false;
            state.PendingOsCheckId = 0;
            state.RetryAttempt = 0;
            state.ConsecutiveUnreadyFailures = 0;
            state.LastLoggedThrottleFailures = 0;
            state.NextAutoConnectAllowedAtMs = 0;
            state.LastConnectedAtMs = null;
            state.OperationVersion = ++_nextOperationVersion;
            state.OsStateVersion++;
            _pendingHidArrivalAddresses.Remove(address);
            if (state.InFlightConnect is { IsCompleted: false })
            {
                state.InFlightInvalidated = true;
            }
            retryCts = DetachCts(ref state.RetryCts);
            probeCts = DetachCts(ref state.DisconnectProbeCts);
            cooldownCts = DetachCts(ref state.AepCooldownCts);
            RecordStateChangeLocked(address, state, notifications);
        }

        CancelAndDispose(retryCts);
        CancelAndDispose(probeCts);
        CancelAndDispose(cooldownCts);
        NotifyStateChanges(notifications);
    }

    public void RemoveTarget(ulong address)
    {
        if (address == 0) return;
        CancellationTokenSource? retryCts = null;
        CancellationTokenSource? probeCts = null;
        CancellationTokenSource? cooldownCts = null;
        var notifications = new List<(ulong Address, RemoteConnectionDisplayState State)>();

        lock (_lock)
        {
            if (!_targets.TryGetValue(address, out var state)) return;
            state.IsTarget = false;
            state.SuppressedByUser = false;
            state.LastFailureOccurred = false;
            state.IsSleeping = false;
            state.WaitingForWake = false;
            state.CanWaitForWake = false;
            state.HasObservedActivity = false;
            state.PendingOsCheckId = 0;
            state.RetryAttempt = 0;
            state.ConsecutiveUnreadyFailures = 0;
            state.LastLoggedThrottleFailures = 0;
            state.NextAutoConnectAllowedAtMs = 0;
            state.LastConnectedAtMs = null;
            state.OperationVersion = ++_nextOperationVersion;
            state.OsStateVersion++;
            _pendingHidArrivalAddresses.Remove(address);
            if (state.InFlightConnect is { IsCompleted: false })
            {
                state.InFlightInvalidated = true;
            }
            retryCts = DetachCts(ref state.RetryCts);
            probeCts = DetachCts(ref state.DisconnectProbeCts);
            cooldownCts = DetachCts(ref state.AepCooldownCts);
            RecordStateChangeLocked(address, state, notifications);
            if (state.InFlightConnect == null)
            {
                _targets.Remove(address);
            }
        }

        CancelAndDispose(retryCts);
        CancelAndDispose(probeCts);
        CancelAndDispose(cooldownCts);
        NotifyStateChanges(notifications);
    }

    public Task<bool> ConnectAsync(ulong address)
    {
        if (address == 0) return Task.FromResult(false);

        Task<bool>? priorInvalidated = null;
        Task<bool>? activeConnect = null;
        TargetState? startedState = null;
        TaskCompletionSource<bool>? startedTcs = null;
        long expectedOpVersion = 0;
        CancellationTokenSource? retryCts = null;
        CancellationTokenSource? probeCts = null;
        CancellationTokenSource? cooldownCts = null;
        var notifications = new List<(ulong Address, RemoteConnectionDisplayState State)>();

        lock (_lock)
        {
            if (_disposed) return Task.FromResult(false);
            if (!_targets.TryGetValue(address, out var state))
            {
                state = new TargetState();
                _targets[address] = state;
            }

            expectedOpVersion = ++_nextOperationVersion;
            state.OperationVersion = expectedOpVersion;
            state.OsStateVersion++;
            state.SuppressedByUser = false;
            state.LastFailureOccurred = false;
            state.IsSleeping = false;
            state.WaitingForWake = false;
            state.CanWaitForWake = false;
            state.PendingOsCheckId = 0;
            state.RetryAttempt = 0;
            state.ConsecutiveUnreadyFailures = 0;
            state.LastLoggedThrottleFailures = 0;
            state.NextAutoConnectAllowedAtMs = 0;
            state.LastConnectedAtMs = null;
            retryCts = DetachCts(ref state.RetryCts);
            probeCts = DetachCts(ref state.DisconnectProbeCts);
            cooldownCts = DetachCts(ref state.AepCooldownCts);

            if (state.InFlightConnect is { IsCompleted: false } existing)
            {
                if (state.InFlightInvalidated)
                {
                    priorInvalidated = existing;
                }
                else
                {
                    activeConnect = existing;
                }
            }
            else
            {
                startedState = state;
                startedTcs = PrepareConnectLocked(address, state, isUserInitiated: true, reason: "explicit", notifications);
                activeConnect = startedTcs.Task;
            }
        }

        CancelAndDispose(retryCts);
        CancelAndDispose(probeCts);
        CancelAndDispose(cooldownCts);
        NotifyStateChanges(notifications);

        if (startedTcs != null)
        {
            _ = ExecuteConnectAsync(address, startedState!, isUserInitiated: true, startedTcs);
        }

        if (activeConnect != null) return activeConnect;
        return ConnectAfterInvalidatedAsync(address, priorInvalidated!, expectedOpVersion);
    }

    private async Task<bool> ConnectAfterInvalidatedAsync(ulong address, Task<bool> priorInvalidated, long expectedOpVersion)
    {
        try
        {
            await priorInvalidated.ConfigureAwait(false);
        }
        catch
        {
        }

        Task<bool> nextConnect;
        TargetState? startedState = null;
        TaskCompletionSource<bool>? startedTcs = null;
        var notifications = new List<(ulong Address, RemoteConnectionDisplayState State)>();

        lock (_lock)
        {
            if (_disposed) return false;
            if (!_targets.TryGetValue(address, out var state) ||
                state.OperationVersion != expectedOpVersion ||
                state.SuppressedByUser)
            {
                return false;
            }

            if (state.InFlightConnect is { IsCompleted: false } existing && !state.InFlightInvalidated)
            {
                nextConnect = existing;
            }
            else
            {
                startedState = state;
                startedTcs = PrepareConnectLocked(address, state, isUserInitiated: true, reason: "explicit", notifications);
                nextConnect = startedTcs.Task;
            }
        }

        NotifyStateChanges(notifications);
        if (startedTcs != null)
        {
            _ = ExecuteConnectAsync(address, startedState!, isUserInitiated: true, startedTcs);
        }

        return await nextConnect.ConfigureAwait(false);
    }

    public void OnOsDeviceConnected(ulong address, string reason)
    {
        if (address == 0) return;
        CancellationTokenSource? probeCts = null;
        CancellationTokenSource? oldCooldownCts = null;
        CancellationTokenSource? newCooldownCts = null;
        CancellationToken newCooldownToken = CancellationToken.None;
        int cooldownDelayMs = 0;
        TargetState? startedState = null;
        TaskCompletionSource<bool>? startedTcs = null;
        var notifications = new List<(ulong Address, RemoteConnectionDisplayState State)>();

        lock (_lock)
        {
            if (_disposed || !_targets.TryGetValue(address, out var state) || !state.IsTarget || state.SuppressedByUser)
            {
                return;
            }

            if (_isDeviceReady(address))
            {
                state.OsStateVersion++;
                state.LastFailureOccurred = false;
                state.IsSleeping = false;
                state.WaitingForWake = false;
                state.PendingOsCheckId = 0;
                RecordStateChangeLocked(address, state, notifications);
            }
            else if (state.InFlightConnect is { IsCompleted: false } ||
                     state.RetryCts != null ||
                     state.PendingOsCheckId != 0)
            {
                AppLogger.Debug(
                    $"AutoReconnect ignoring {reason} for 0x{address:X12} while connect/retry is active",
                    "BluetoothManager");
            }
            else
            {
                long now = _nowMs();
                long remainingCooldownMs = state.NextAutoConnectAllowedAtMs - now;
                if (remainingCooldownMs > 0)
                {
                    if (state.AepCooldownCts == null && state.DisconnectProbeCts == null)
                    {
                        cooldownDelayMs = (int)Math.Min(int.MaxValue, remainingCooldownMs);
                        newCooldownCts = new CancellationTokenSource();
                        newCooldownToken = newCooldownCts.Token;
                        state.AepCooldownCts = newCooldownCts;
                        startedState = state;
                        string throttleMessage =
                            $"AutoReconnect throttling {reason} for 0x{address:X12} " +
                            $"(failures={state.ConsecutiveUnreadyFailures}, cooldown_ms={cooldownDelayMs})";
                        if (state.LastLoggedThrottleFailures != state.ConsecutiveUnreadyFailures)
                        {
                            state.LastLoggedThrottleFailures = state.ConsecutiveUnreadyFailures;
                            AppLogger.Info(throttleMessage, "BluetoothManager");
                        }
                        else
                        {
                            AppLogger.Debug(throttleMessage, "BluetoothManager");
                        }
                    }
                    else
                    {
                        AppLogger.Debug(
                            $"AutoReconnect coalesced {reason} for 0x{address:X12} during cooldown",
                            "BluetoothManager");
                    }
                }
                else
                {
                    state.OsStateVersion++;
                    state.RetryAttempt = state.ConsecutiveUnreadyFailures > 0
                        ? RetryDelaysMs.Length
                        : 0;
                    state.PendingOsCheckId = 0;
                    probeCts = DetachCts(ref state.DisconnectProbeCts);
                    oldCooldownCts = DetachCts(ref state.AepCooldownCts);
                    startedState = state;
                    startedTcs = PrepareConnectLocked(address, state, isUserInitiated: false, reason, notifications);
                }
            }
        }

        CancelAndDispose(probeCts);
        CancelAndDispose(oldCooldownCts);
        NotifyStateChanges(notifications);

        if (startedTcs != null)
        {
            _ = ExecuteConnectAsync(address, startedState!, isUserInitiated: false, startedTcs);
        }
        else if (newCooldownCts != null)
        {
            _ = RunAepCooldownProbeAsync(address, startedState!, cooldownDelayMs, newCooldownCts, newCooldownToken);
        }
    }

    public void OnOsDeviceDisconnected(ulong address)
    {
        if (address == 0) return;
        CancellationTokenSource? retryCts = null;
        CancellationTokenSource? probeCts = null;
        CancellationTokenSource? cooldownCts = null;
        var notifications = new List<(ulong Address, RemoteConnectionDisplayState State)>();

        lock (_lock)
        {
            if (!_targets.TryGetValue(address, out var state)) return;
            if (state.LastConnectedAtMs is { } lastConnectedAtMs &&
                _nowMs() - lastConnectedAtMs >= StableConnectionDurationMs)
            {
                state.ConsecutiveUnreadyFailures = 0;
                state.LastLoggedThrottleFailures = 0;
                state.NextAutoConnectAllowedAtMs = 0;
                state.LastConnectedAtMs = null;
            }
            if (state.ConsecutiveUnreadyFailures == 0)
            {
                state.RetryAttempt = 0;
            }
            state.OsStateVersion++;
            state.IsSleeping = !state.SuppressedByUser && state.IsTarget;
            state.LastFailureOccurred = false;
            state.WaitingForWake = false;
            state.PendingOsCheckId = 0;
            _pendingHidArrivalAddresses.Remove(address);
            retryCts = DetachCts(ref state.RetryCts);
            probeCts = DetachCts(ref state.DisconnectProbeCts);
            cooldownCts = DetachCts(ref state.AepCooldownCts);
            RecordStateChangeLocked(address, state, notifications);
        }

        CancelAndDispose(retryCts);
        CancelAndDispose(probeCts);
        CancelAndDispose(cooldownCts);
        NotifyStateChanges(notifications);
    }

    public void OnConnectionStatusChanged(ulong address, bool connected)
    {
        if (address == 0) return;
        CancellationTokenSource? oldRetryCts = null;
        CancellationTokenSource? oldProbeCts = null;
        CancellationTokenSource? oldCooldownCts = null;
        CancellationTokenSource? newProbeCts = null;
        CancellationToken newProbeToken = CancellationToken.None;
        int probeDelayMs = DisconnectProbeDelayMs;
        var notifications = new List<(ulong Address, RemoteConnectionDisplayState State)>();

        lock (_lock)
        {
            if (_disposed || !_targets.TryGetValue(address, out var state)) return;

            long now = _nowMs();
            state.OsStateVersion++;
            if (connected)
            {
                if (state.LastConnectedAtMs == null)
                {
                    state.LastConnectedAtMs = now;
                }
                state.RetryAttempt = 0;
                state.LastFailureOccurred = false;
                state.IsSleeping = false;
                state.WaitingForWake = false;
                state.PendingOsCheckId = 0;
                oldRetryCts = DetachCts(ref state.RetryCts);
                oldProbeCts = DetachCts(ref state.DisconnectProbeCts);
                oldCooldownCts = DetachCts(ref state.AepCooldownCts);
            }
            else
            {
                bool inFlightActive = state.InFlightConnect is { IsCompleted: false };
                long? shortFlapDurationMs = null;
                int flapFailures = 0;
                if (state.LastConnectedAtMs is { } lastConnectedAtMs)
                {
                    long connectedDurationMs = now - lastConnectedAtMs;
                    state.LastConnectedAtMs = null;
                    if (!inFlightActive)
                    {
                        if (connectedDurationMs < StableConnectionDurationMs)
                        {
                            state.ConsecutiveUnreadyFailures++;
                            int flapCooldownMs = GetAepCooldownMs(state.ConsecutiveUnreadyFailures);
                            state.NextAutoConnectAllowedAtMs = Math.Max(state.NextAutoConnectAllowedAtMs, now + flapCooldownMs);
                            shortFlapDurationMs = connectedDurationMs;
                            flapFailures = state.ConsecutiveUnreadyFailures;
                        }
                        else
                        {
                            state.ConsecutiveUnreadyFailures = 0;
                            state.LastLoggedThrottleFailures = 0;
                            state.NextAutoConnectAllowedAtMs = 0;
                        }
                    }
                }

                oldCooldownCts = DetachCts(ref state.AepCooldownCts);
                if (state.IsTarget && !state.SuppressedByUser && !inFlightActive)
                {
                    state.LastFailureOccurred = false;
                    state.IsSleeping = false;
                    state.WaitingForWake = false;
                    state.PendingOsCheckId = 0;
                    oldRetryCts = DetachCts(ref state.RetryCts);
                    oldProbeCts = DetachCts(ref state.DisconnectProbeCts);
                    long remainingCooldownMs = state.NextAutoConnectAllowedAtMs - now;
                    if (remainingCooldownMs > probeDelayMs)
                    {
                        probeDelayMs = (int)Math.Min(int.MaxValue, remainingCooldownMs);
                    }
                    newProbeCts = new CancellationTokenSource();
                    newProbeToken = newProbeCts.Token;
                    state.DisconnectProbeCts = newProbeCts;
                }

                if (shortFlapDurationMs is { } flapMs)
                {
                    AppLogger.Info(
                        $"AutoReconnect detected short-lived flap for 0x{address:X12} " +
                        $"(connected_ms={flapMs}, failures={flapFailures}, probe_delay_ms={probeDelayMs})",
                        "BluetoothManager");
                }
            }

            RecordStateChangeLocked(address, state, notifications);
        }

        CancelAndDispose(oldRetryCts);
        CancelAndDispose(oldProbeCts);
        CancelAndDispose(oldCooldownCts);
        NotifyStateChanges(notifications);

        if (newProbeCts != null)
        {
            _ = RunDisconnectProbeAsync(address, newProbeCts, newProbeToken, probeDelayMs);
        }
    }

    public void NotifySystemResume()
    {
        CancellationTokenSource? oldSweepCts = null;
        CancellationTokenSource? newSweepCts = null;
        CancellationToken newSweepToken = CancellationToken.None;
        var toCancel = new List<CancellationTokenSource?>();
        var notifications = new List<(ulong Address, RemoteConnectionDisplayState State)>();

        lock (_lock)
        {
            if (_disposed) return;

            bool anyEligible = false;
            foreach (var (addr, state) in _targets)
            {
                if (!state.IsTarget || state.SuppressedByUser) continue;
                anyEligible = true;
                state.RetryAttempt = 0;
                state.ConsecutiveUnreadyFailures = 0;
                state.LastLoggedThrottleFailures = 0;
                state.NextAutoConnectAllowedAtMs = 0;
                state.LastConnectedAtMs = null;
                state.HasObservedActivity = false;
                state.LastFailureOccurred = false;
                state.PendingOsCheckId = 0;
                toCancel.Add(DetachCts(ref state.RetryCts));
                toCancel.Add(DetachCts(ref state.DisconnectProbeCts));
                toCancel.Add(DetachCts(ref state.AepCooldownCts));
                RecordStateChangeLocked(addr, state, notifications);
            }

            oldSweepCts = DetachCts(ref _resumeSweepCts);
            if (anyEligible)
            {
                newSweepCts = new CancellationTokenSource();
                newSweepToken = newSweepCts.Token;
                _resumeSweepCts = newSweepCts;
            }
        }

        CancelAndDispose(oldSweepCts);
        CancelAndDisposeAll(toCancel);
        NotifyStateChanges(notifications);

        if (newSweepCts != null)
        {
            _ = RunResumeSweepAsync(newSweepCts, newSweepToken);
        }
    }

    public void NotifyHidDeviceArrival(ulong? targetAddress = null)
    {
        CancellationTokenSource? newCts = null;
        CancellationToken newToken = CancellationToken.None;
        int delayMs = 0;

        lock (_lock)
        {
            if (_disposed) return;

            bool anyCandidate;
            if (targetAddress is { } specificAddr)
            {
                anyCandidate = specificAddr != 0 &&
                    _targets.TryGetValue(specificAddr, out var state) &&
                    IsAutoConnectCandidateLocked(specificAddr, state, respectRetryBudget: true);
            }
            else
            {
                anyCandidate = _targets.Any(pair =>
                    IsAutoConnectCandidateLocked(pair.Key, pair.Value, respectRetryBudget: true));
            }

            if (!anyCandidate) return;

            if (targetAddress is { } addr)
            {
                if (!_pendingHidArrivalAll)
                {
                    _pendingHidArrivalAddresses.Add(addr);
                }
            }
            else
            {
                _pendingHidArrivalAll = true;
                _pendingHidArrivalAddresses.Clear();
            }

            if (_hidArrivalCts != null)
            {
                // Already scheduled and waiting to coalesce bursty HID arrivals.
                return;
            }

            long elapsed = _nowMs() - _lastHidArrivalProbeMs;
            int cooldownRemaining = elapsed < HidArrivalMinIntervalMs
                ? (int)(HidArrivalMinIntervalMs - elapsed)
                : 0;
            delayMs = Math.Max(HidArrivalDebounceMs, cooldownRemaining);
            newCts = new CancellationTokenSource();
            newToken = newCts.Token;
            _hidArrivalCts = newCts;
        }

        _ = RunDebouncedHidArrivalAsync(newCts, newToken, delayMs);
    }

    private bool IsAutoConnectCandidateLocked(ulong address, TargetState state, bool respectRetryBudget)
    {
        if (!state.IsTarget || state.SuppressedByUser || _isDeviceReady(address) ||
            state.InFlightConnect is { IsCompleted: false })
        {
            return false;
        }

        if (respectRetryBudget &&
            (state.RetryCts != null ||
             state.DisconnectProbeCts != null ||
             state.AepCooldownCts != null ||
             state.RetryAttempt >= RetryDelaysMs.Length ||
             _nowMs() < state.NextAutoConnectAllowedAtMs))
        {
            return false;
        }

        return true;
    }

    public void NotifyRemoteActivity(ulong address)
    {
        if (address == 0) return;
        CancellationTokenSource? cooldownCts = null;
        var notifications = new List<(ulong Address, RemoteConnectionDisplayState State)>();
        lock (_lock)
        {
            if (_disposed || !_targets.TryGetValue(address, out var state)) return;
            state.HasObservedActivity = true;
            state.CanWaitForWake = false;
            state.ConsecutiveUnreadyFailures = 0;
            state.LastLoggedThrottleFailures = 0;
            state.NextAutoConnectAllowedAtMs = 0;
            cooldownCts = DetachCts(ref state.AepCooldownCts);
            if (state.WaitingForWake)
            {
                state.WaitingForWake = false;
                RecordStateChangeLocked(address, state, notifications);
            }
        }
        CancelAndDispose(cooldownCts);
        NotifyStateChanges(notifications);
    }

    private TaskCompletionSource<bool> PrepareConnectLocked(
        ulong address,
        TargetState state,
        bool isUserInitiated,
        string reason,
        List<(ulong Address, RemoteConnectionDisplayState State)> notifications)
    {
        AppLogger.Info($"AutoReconnect initiating ConnectAsync for 0x{address:X12} (reason={reason})", "BluetoothManager");
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        state.LastFailureOccurred = false;
        state.IsSleeping = false;
        state.WaitingForWake = false;
        if (isUserInitiated)
        {
            state.CanWaitForWake = false;
        }
        else if (reason != "retry")
        {
            state.CanWaitForWake = !state.HasObservedActivity;
        }
        state.InFlightConnect = tcs.Task;
        state.InFlightInvalidated = false;
        RecordStateChangeLocked(address, state, notifications);
        return tcs;
    }

    private async Task ExecuteConnectAsync(
        ulong address,
        TargetState state,
        bool isUserInitiated,
        TaskCompletionSource<bool> tcs)
    {
        bool ok = false;
        try
        {
            ok = await _connectImplAsync(address).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"AutoReconnect ConnectAsync failed with exception for 0x{address:X12}", ex, "BluetoothManager");
            ok = false;
        }

        CancellationTokenSource? retryCts = null;
        CancellationToken retryToken = CancellationToken.None;
        int retryDelayMs = 0;
        bool shouldCheckOsForRetry = false;
        long osCheckId = 0;
        long capturedOpVersion = 0;
        long capturedOsVersion = 0;
        var notifications = new List<(ulong Address, RemoteConnectionDisplayState State)>();

        try
        {
            lock (_lock)
            {
                bool isCurrentTask = ReferenceEquals(state.InFlightConnect, tcs.Task);
                bool wasInvalidated = isCurrentTask && state.InFlightInvalidated;
                bool isActiveCurrentTask = isCurrentTask && !wasInvalidated;
                if (isCurrentTask)
                {
                    state.InFlightConnect = null;
                    state.InFlightInvalidated = false;
                }

                if (_disposed)
                {
                    if (!state.IsTarget && state.InFlightConnect == null)
                    {
                        _targets.Remove(address);
                    }
                }
                else if (!state.IsTarget)
                {
                    if (isUserInitiated && !ok && !_isDeviceReady(address) && !state.SuppressedByUser && isActiveCurrentTask)
                    {
                        state.LastFailureOccurred = true;
                        state.IsSleeping = false;
                        state.WaitingForWake = false;
                        RecordStateChangeLocked(address, state, notifications);
                    }
                    else if (state.InFlightConnect == null)
                    {
                        state.LastFailureOccurred = false;
                        state.IsSleeping = false;
                        state.WaitingForWake = false;
                        RecordStateChangeLocked(address, state, notifications);
                        _targets.Remove(address);
                    }
                }
                else if (ok || _isDeviceReady(address))
                {
                    state.RetryAttempt = 0;
                    state.LastFailureOccurred = false;
                    state.IsSleeping = false;
                    state.WaitingForWake = false;
                    state.LastConnectedAtMs = _nowMs();
                    if (isUserInitiated)
                    {
                        state.ConsecutiveUnreadyFailures = 0;
                        state.LastLoggedThrottleFailures = 0;
                        state.NextAutoConnectAllowedAtMs = 0;
                    }
                    RecordStateChangeLocked(address, state, notifications);
                }
                else if (!state.SuppressedByUser && state.RetryAttempt < RetryDelaysMs.Length && isActiveCurrentTask)
                {
                    state.ConsecutiveUnreadyFailures++;
                    int cooldownMs = GetAepCooldownMs(state.ConsecutiveUnreadyFailures);
                    state.NextAutoConnectAllowedAtMs = Math.Max(state.NextAutoConnectAllowedAtMs, _nowMs() + cooldownMs);
                    shouldCheckOsForRetry = true;
                    osCheckId = ++_nextOsCheckId;
                    state.PendingOsCheckId = osCheckId;
                    capturedOpVersion = state.OperationVersion;
                    capturedOsVersion = state.OsStateVersion;
                }
                else
                {
                    if (!state.SuppressedByUser && isActiveCurrentTask)
                    {
                        state.ConsecutiveUnreadyFailures++;
                        int cooldownMs = GetAepCooldownMs(state.ConsecutiveUnreadyFailures);
                        state.NextAutoConnectAllowedAtMs = Math.Max(state.NextAutoConnectAllowedAtMs, _nowMs() + cooldownMs);
                        if (!isUserInitiated && state.CanWaitForWake)
                        {
                            state.WaitingForWake = true;
                            state.LastFailureOccurred = false;
                        }
                        else
                        {
                            state.LastFailureOccurred = true;
                            state.WaitingForWake = false;
                        }
                        state.IsSleeping = false;
                    }
                    RecordStateChangeLocked(address, state, notifications);
                }
            }

            NotifyStateChanges(notifications);
        }
        finally
        {
            tcs.TrySetResult(ok);
        }

        if (!shouldCheckOsForRetry) return;

        bool osConnected = false;
        try
        {
            osConnected = await _isDeviceOsConnectedAsync(address).ConfigureAwait(false);
        }
        catch
        {
            osConnected = false;
        }

        CancellationTokenSource? oldRetryCts = null;
        var postCheckNotifications = new List<(ulong Address, RemoteConnectionDisplayState State)>();

        lock (_lock)
        {
            bool isTrackedState = _targets.TryGetValue(address, out var current) && ReferenceEquals(current, state);
            if (state.PendingOsCheckId == osCheckId)
            {
                state.PendingOsCheckId = 0;
            }

            if (isTrackedState)
            {
                if (!osConnected)
                {
                    if (isUserInitiated &&
                        state.OperationVersion == capturedOpVersion && state.OsStateVersion == capturedOsVersion)
                    {
                        state.ConsecutiveUnreadyFailures = 0;
                        state.LastLoggedThrottleFailures = 0;
                        state.NextAutoConnectAllowedAtMs = 0;
                    }
                    if (!_disposed && state.IsTarget && !state.SuppressedByUser && !_isDeviceReady(address) &&
                        state.OperationVersion == capturedOpVersion && state.OsStateVersion == capturedOsVersion &&
                        state.InFlightConnect is not { IsCompleted: false } &&
                        state.RetryCts == null && state.DisconnectProbeCts == null)
                    {
                        state.IsSleeping = true;
                        state.LastFailureOccurred = false;
                        state.WaitingForWake = false;
                    }
                }
                else if (!_disposed && state.IsTarget && !state.SuppressedByUser && !_isDeviceReady(address) &&
                         state.OperationVersion == capturedOpVersion && state.OsStateVersion == capturedOsVersion &&
                         state.InFlightConnect is not { IsCompleted: false } &&
                         state.RetryAttempt < RetryDelaysMs.Length)
                {
                    retryDelayMs = RetryDelaysMs[state.RetryAttempt++];
                    oldRetryCts = DetachCts(ref state.RetryCts);
                    retryCts = new CancellationTokenSource();
                    retryToken = retryCts.Token;
                    state.RetryCts = retryCts;
                }

                RecordStateChangeLocked(address, state, postCheckNotifications);
            }
        }

        CancelAndDispose(oldRetryCts);
        NotifyStateChanges(postCheckNotifications);

        if (!osConnected)
        {
            AppLogger.Debug($"0x{address:X12} is disconnected at OS Bluetooth level; waiting for online event", "BluetoothManager");
            return;
        }
        if (retryCts == null) return;
        AppLogger.Info(
            $"0x{address:X12} is OS-connected after {(isUserInitiated ? "explicit" : "auto")} ConnectAsync failure; scheduling retry in {retryDelayMs}ms",
            "BluetoothManager");
        _ = RunRetryAfterDelayAsync(address, state, retryDelayMs, retryCts, retryToken);
    }

    private async Task RunRetryAfterDelayAsync(ulong address, TargetState state, int delayMs, CancellationTokenSource cts, CancellationToken token)
    {
        bool proceed = false;
        try
        {
            await _delayAsync(delayMs, token).ConfigureAwait(false);
            proceed = !token.IsCancellationRequested;
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            var notifications = new List<(ulong Address, RemoteConnectionDisplayState State)>();
            lock (_lock)
            {
                if (ReferenceEquals(state.RetryCts, cts))
                {
                    state.RetryCts = null;
                }
                if (!proceed && _targets.TryGetValue(address, out var current) && ReferenceEquals(current, state))
                {
                    RecordStateChangeLocked(address, state, notifications);
                }
            }
            try { cts.Dispose(); } catch { }
            NotifyStateChanges(notifications);
        }

        if (proceed)
        {
            await ProbeAndConnectTargetAsync(address, reason: "retry", respectRetryBudget: false).ConfigureAwait(false);
        }
    }

    private static int GetAepCooldownMs(int consecutiveFailures)
    {
        int index = Math.Clamp(consecutiveFailures - 1, 0, AepCooldownDelaysMs.Length - 1);
        return AepCooldownDelaysMs[index];
    }

    private async Task RunAepCooldownProbeAsync(ulong address, TargetState state, int delayMs, CancellationTokenSource cts, CancellationToken token)
    {
        bool proceed = false;
        try
        {
            await _delayAsync(delayMs, token).ConfigureAwait(false);
            proceed = !token.IsCancellationRequested;
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(state.AepCooldownCts, cts))
                {
                    state.AepCooldownCts = null;
                }
            }
            try { cts.Dispose(); } catch { }
        }

        if (proceed)
        {
            await ProbeAndConnectTargetAsync(address, reason: "aep_cooldown", respectRetryBudget: false).ConfigureAwait(false);
        }
    }

    private async Task RunDisconnectProbeAsync(ulong address, CancellationTokenSource cts, CancellationToken token, int delayMs)
    {
        bool proceed = false;
        try
        {
            await _delayAsync(delayMs, token).ConfigureAwait(false);
            proceed = !token.IsCancellationRequested;
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            var notifications = new List<(ulong Address, RemoteConnectionDisplayState State)>();
            lock (_lock)
            {
                if (_targets.TryGetValue(address, out var state))
                {
                    if (ReferenceEquals(state.DisconnectProbeCts, cts))
                    {
                        state.DisconnectProbeCts = null;
                    }
                    if (!proceed)
                    {
                        RecordStateChangeLocked(address, state, notifications);
                    }
                }
            }
            try { cts.Dispose(); } catch { }
            NotifyStateChanges(notifications);
        }

        if (proceed)
        {
            await ProbeAndConnectTargetAsync(address, reason: "disconnect_probe", respectRetryBudget: false).ConfigureAwait(false);
        }
    }

    private async Task RunResumeSweepAsync(CancellationTokenSource cts, CancellationToken token)
    {
        try
        {
            int elapsed = 0;
            foreach (int targetMs in ResumeSweepDelaysMs)
            {
                int stepDelay = Math.Max(0, targetMs - elapsed);
                elapsed = targetMs;
                await _delayAsync(stepDelay, token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;
                await ProbeAndReconnectTargetsAsync("system_resume", targetAddresses: null, respectRetryBudget: false)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(_resumeSweepCts, cts))
                {
                    _resumeSweepCts = null;
                }
            }
            try { cts.Dispose(); } catch { }
        }
    }

    private async Task RunDebouncedHidArrivalAsync(CancellationTokenSource cts, CancellationToken token, int delayMs)
    {
        try
        {
            if (delayMs > 0)
            {
                await _delayAsync(delayMs, token).ConfigureAwait(false);
            }
            if (token.IsCancellationRequested) return;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(_hidArrivalCts, cts))
                {
                    _hidArrivalCts = null;
                }
            }
            try { cts.Dispose(); } catch { }
        }

        ulong[]? specificAddresses;
        bool probeAll;
        lock (_lock)
        {
            if (_disposed) return;
            _lastHidArrivalProbeMs = _nowMs();
            probeAll = _pendingHidArrivalAll;
            specificAddresses = probeAll ? null : _pendingHidArrivalAddresses.ToArray();
            _pendingHidArrivalAll = false;
            _pendingHidArrivalAddresses.Clear();
        }

        await ProbeAndReconnectTargetsAsync("hid_arrival", specificAddresses, respectRetryBudget: true)
            .ConfigureAwait(false);
    }

    private async Task ProbeAndReconnectTargetsAsync(string reason, ulong[]? targetAddresses, bool respectRetryBudget)
    {
        ulong[] candidates;
        lock (_lock)
        {
            if (_disposed) return;
            IEnumerable<KeyValuePair<ulong, TargetState>> scope = targetAddresses != null
                ? targetAddresses
                    .Distinct()
                    .Select(addr => _targets.TryGetValue(addr, out var s)
                        ? new KeyValuePair<ulong, TargetState>(addr, s)
                        : default)
                    .Where(pair => pair.Key != 0 && pair.Value != null)
                : _targets;

            candidates = scope
                .Where(pair => IsAutoConnectCandidateLocked(pair.Key, pair.Value, respectRetryBudget))
                .Select(pair => pair.Key)
                .ToArray();
        }

        foreach (ulong address in candidates)
        {
            await ProbeAndConnectTargetAsync(address, reason, respectRetryBudget).ConfigureAwait(false);
        }
    }

    private async Task ProbeAndConnectTargetAsync(ulong address, string reason, bool respectRetryBudget)
    {
        long capturedOpVersion;
        long capturedOsVersion;
        long osCheckId = 0;
        var earlyNotifications = new List<(ulong Address, RemoteConnectionDisplayState State)>();
        bool shouldProbe = false;

        lock (_lock)
        {
            if (_disposed || !_targets.TryGetValue(address, out var state))
            {
                return;
            }

            if (!IsAutoConnectCandidateLocked(address, state, respectRetryBudget))
            {
                if (reason is "disconnect_probe" or "retry" or "aep_cooldown")
                {
                    RecordStateChangeLocked(address, state, earlyNotifications);
                }
                capturedOpVersion = 0;
                capturedOsVersion = 0;
            }
            else
            {
                shouldProbe = true;
                capturedOpVersion = state.OperationVersion;
                capturedOsVersion = state.OsStateVersion;
                if (reason is "disconnect_probe" or "retry" or "aep_cooldown")
                {
                    osCheckId = ++_nextOsCheckId;
                    state.PendingOsCheckId = osCheckId;
                }
            }
        }

        if (!shouldProbe)
        {
            NotifyStateChanges(earlyNotifications);
            return;
        }

        bool osConnected;
        try
        {
            osConnected = await _isDeviceOsConnectedAsync(address).ConfigureAwait(false);
        }
        catch
        {
            osConnected = false;
        }

        TargetState? startedState = null;
        TaskCompletionSource<bool>? startedTcs = null;
        var notifications = new List<(ulong Address, RemoteConnectionDisplayState State)>();

        lock (_lock)
        {
            if (!_targets.TryGetValue(address, out var state))
            {
                return;
            }

            if (osCheckId != 0 && state.PendingOsCheckId == osCheckId)
            {
                state.PendingOsCheckId = 0;
            }

            if (!osConnected)
            {
                if (reason is "disconnect_probe" or "retry" or "aep_cooldown" &&
                    !_disposed && state.IsTarget && !state.SuppressedByUser && !_isDeviceReady(address) &&
                    state.OperationVersion == capturedOpVersion &&
                    state.OsStateVersion == capturedOsVersion &&
                    state.InFlightConnect is not { IsCompleted: false } &&
                    state.RetryCts == null && state.DisconnectProbeCts == null)
                {
                    state.IsSleeping = true;
                    state.LastFailureOccurred = false;
                    state.WaitingForWake = false;
                }
                RecordStateChangeLocked(address, state, notifications);
            }
            else if (!_disposed &&
                     state.OperationVersion == capturedOpVersion &&
                     state.OsStateVersion == capturedOsVersion &&
                     IsAutoConnectCandidateLocked(address, state, respectRetryBudget))
            {
                if ((reason == "aep_cooldown" || reason == "disconnect_probe") && state.ConsecutiveUnreadyFailures > 0)
                {
                    state.RetryAttempt = RetryDelaysMs.Length;
                }
                startedState = state;
                startedTcs = PrepareConnectLocked(address, state, isUserInitiated: false, reason, notifications);
            }
            else
            {
                RecordStateChangeLocked(address, state, notifications);
            }
        }

        NotifyStateChanges(notifications);
        if (startedTcs != null)
        {
            _ = ExecuteConnectAsync(address, startedState!, isUserInitiated: false, startedTcs);
        }
    }

    private static CancellationTokenSource? DetachCts(ref CancellationTokenSource? slot)
    {
        var cts = slot;
        slot = null;
        return cts;
    }

    private static void CancelAndDispose(CancellationTokenSource? cts)
    {
        if (cts == null) return;
        try { cts.Cancel(); } catch { }
        try { cts.Dispose(); } catch { }
    }

    private static void CancelAndDisposeAll(List<CancellationTokenSource?> list)
    {
        foreach (var cts in list) CancelAndDispose(cts);
    }

    public void Dispose()
    {
        List<CancellationTokenSource?> toCancel;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _pendingHidArrivalAll = false;
            _pendingHidArrivalAddresses.Clear();
            toCancel = new List<CancellationTokenSource?>
            {
                DetachCts(ref _resumeSweepCts),
                DetachCts(ref _hidArrivalCts)
            };
            foreach (var state in _targets.Values)
            {
                state.IsTarget = false;
                state.PendingOsCheckId = 0;
                state.ConsecutiveUnreadyFailures = 0;
                state.LastLoggedThrottleFailures = 0;
                state.NextAutoConnectAllowedAtMs = 0;
                state.LastConnectedAtMs = null;
                state.OperationVersion = ++_nextOperationVersion;
                state.OsStateVersion++;
                toCancel.Add(DetachCts(ref state.RetryCts));
                toCancel.Add(DetachCts(ref state.DisconnectProbeCts));
                toCancel.Add(DetachCts(ref state.AepCooldownCts));
            }
            _targets.Clear();
        }

        CancelAndDisposeAll(toCancel);
    }
}
