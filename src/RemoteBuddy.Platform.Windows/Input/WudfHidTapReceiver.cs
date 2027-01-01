// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;

namespace RemoteBuddy.Platform.Windows.Input;

public enum WudfTapStatus
{
    Idle,
    Starting,
    Connected,
    Unavailable,
    Failed,
    Disconnected
}

public sealed record WudfTapTargetConfig(
    ulong BluetoothAddress,
    string SourceKey,
    bool ExclusiveSourceVerified,
    HidOverGattLayout? HogpLayout = null,
    bool ObserveOnly = false,
    HidHookNonManagedSpec? NonManaged = null);

public sealed record WudfTapRawEvent(
    ulong BluetoothAddress,
    string Kind,
    string RawHex,
    int ByteCount,
    bool Intercepted);

/// <summary>
/// Loopback control and event server for the Frida Gadget injected into WUDFHost.exe.
/// Enforces per-session token authentication and a fail-open lease so native input
/// resumes automatically if the application exits or disconnects.
/// </summary>
public sealed class WudfHidTapReceiver : IDisposable
{
    public const int DefaultLeaseMs = 4000;
    public const int LeaseRenewIntervalMs = 1500;
    public const long HogpReloadThrottleMs = 20000;
    public const int DefaultStartingTimeoutMs = 12_000;
    public const int DefaultAuthHandshakeTimeoutMs = 5_000;

    public event Action<ulong, RemoteButton, bool, bool>? KeyboardButtonEvent;
    public event Action<ulong, RemoteButton, bool, bool>? ConsumerButtonEvent;
    public event Action<ulong, RemoteButton, bool, string>? ForcedButtonReleaseRequested;
    public event Action<ulong, byte[]>? HogpReportReceived;
    public event Action<ulong>? HogpReleaseAllRequested;
    public event Action<WudfTapRawEvent>? RawEventReceived;
    public event Action<WudfTapStatus, string>? StatusChanged;

    /// <summary>
    /// Optional per-address remote definition resolver so vendor-private keyboard usages
    /// (e.g. Xiaomi 0xF1 Back, 0x80/0x81 volume) are decoded from Hook reports.
    /// </summary>
    public Func<ulong, IRemoteDefinition?>? DefinitionResolver { get; set; }

    /// <summary>
    /// Optional override for staging a fresh Gadget script on HOGP hook stall.
    /// Defaults to <see cref="WudfHostInjector.EnsureInjected"/>.
    /// </summary>
    public Func<int, int, string, long, WudfInjectResult>? ScriptReloadHandler { get; set; }

    private readonly object _lock = new();
    private readonly Dictionary<ulong, WudfTapTargetConfig> _targets = [];
    private readonly Dictionary<string, ulong> _addressesBySourceKey = new(StringComparer.OrdinalIgnoreCase);
    private bool _hasAuthoritativeTargets;
    private readonly Dictionary<ulong, HashSet<byte>> _activeKeyboardUsages = [];
    private readonly Dictionary<ulong, ushort> _activeConsumerUsage = [];
    private TcpListener? _listener;
    private TcpClient? _client;
    private StreamWriter? _writer;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private Timer? _leaseTimer;
    private Timer? _startingTimer;
    private long _startGeneration;
    private int _pendingHostPid;
    private Action<int>? _pendingDisarmConfig;
    private string _sessionToken = string.Empty;
    private volatile WudfTapStatus _status = WudfTapStatus.Idle;
    private volatile bool _isAuthenticated;
    private volatile bool _hookInstalled;
    private string _hogpHookState = "idle";
    private string _lastHogpHeartbeatSummary = string.Empty;
    private string _sourceEntryStatus = "unknown";
    private string _lastConnectSource = "unknown";
    private int _hostPid;
    private long _reloadNonce;
    private long _lastReloadRequestMs;
    private string _lastReason = string.Empty;
    private Task _statusDispatchChain = Task.CompletedTask;

    public WudfTapStatus Status => _status;
    public bool IsActive => _status == WudfTapStatus.Connected && _isAuthenticated && _hookInstalled;
    public bool IsHogpHookReady => IsActive && string.Equals(_hogpHookState, "ready", StringComparison.OrdinalIgnoreCase);
    public string SourceEntryStatus => _sourceEntryStatus;
    public string LastConnectSource => _lastConnectSource;
    public string LastReason => _lastReason;
    public int ListenPort { get; private set; }
    internal string SessionTokenForTest => _sessionToken;

    /// <summary>How long to wait for the Gadget to connect before failing the Starting state.</summary>
    internal TimeSpan StartingTimeout { get; set; } = TimeSpan.FromMilliseconds(DefaultStartingTimeoutMs);

    /// <summary>How long an accepted loopback TCP client has to complete the ready handshake before being closed.</summary>
    internal TimeSpan AuthHandshakeTimeout { get; set; } = TimeSpan.FromMilliseconds(DefaultAuthHandshakeTimeoutMs);
    public IReadOnlyCollection<ulong> ActiveAddresses { get { lock (_lock) return _targets.Keys.ToArray(); } }

    public IReadOnlyList<WudfTapTargetConfig> ActiveTargets { get { lock (_lock) return _targets.Values.ToArray(); } }

    public bool HasTarget(ulong address) { lock (_lock) return _targets.ContainsKey(address); }

    public WudfTapTargetConfig? GetTarget(ulong address)
    {
        lock (_lock) return _targets.TryGetValue(address, out var target) ? target : null;
    }

    /// <summary>
    /// Marks a newly created receiver as starting before its injection task is scheduled,
    /// so a concurrent target sync does not dispose and re-inject the same WUDFHost PID.
    /// </summary>
    public void MarkStartPending()
    {
        lock (_lock)
        {
            if (_status == WudfTapStatus.Idle)
            {
                SetStatusLocked(WudfTapStatus.Starting, "injecting");
                ArmStartingTimerLocked();
            }
        }
    }

    public void MarkStartPending(IReadOnlyList<WudfTapTargetConfig> initialTargets)
    {
        lock (_lock)
        {
            _targets.Clear();
            _addressesBySourceKey.Clear();
            foreach (var target in initialTargets)
            {
                _targets[target.BluetoothAddress] = target;
                _addressesBySourceKey[target.SourceKey] = target.BluetoothAddress;
            }
            _hasAuthoritativeTargets = true;
            if (_status == WudfTapStatus.Idle)
            {
                SetStatusLocked(WudfTapStatus.Starting, "injecting");
                ArmStartingTimerLocked();
            }
        }
    }

    public bool StartServer(WudfTapTargetConfig target, string? sessionToken = null) =>
        StartServer([target], sessionToken);

    public bool StartServer(IReadOnlyList<WudfTapTargetConfig> targets, string? sessionToken = null) =>
        StartServerCore(targets, sessionToken, armStartingTimer: true);

    private bool StartServerCore(IReadOnlyList<WudfTapTargetConfig> targets, string? sessionToken, bool armStartingTimer)
    {
        lock (_lock)
        {
            // UpdateTargets (or MarkStartPending with initial targets) may have added,
            // updated, or removed devices while StartAndInject was queued on a background
            // task. Use that authoritative snapshot instead of merging back stale entries.
            var effectiveTargets = _hasAuthoritativeTargets
                ? _targets.Values.ToArray()
                : targets.ToArray();
            StopLocked();
            foreach (var target in effectiveTargets)
            {
                _targets[target.BluetoothAddress] = target;
                _addressesBySourceKey[target.SourceKey] = target.BluetoothAddress;
            }
            _hasAuthoritativeTargets = true;
            _sessionToken = string.IsNullOrWhiteSpace(sessionToken)
                ? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant()
                : sessionToken;
            _isAuthenticated = false;
            _hookInstalled = false;
            _hogpHookState = "idle";
            _sourceEntryStatus = "unknown";
            _lastConnectSource = "unknown";

            try
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start(1);
                var cts = new CancellationTokenSource();
                _listener = listener;
                ListenPort = ((IPEndPoint)listener.LocalEndpoint).Port;
                _cts = cts;
                SetStatusLocked(WudfTapStatus.Starting, "listening");
                if (armStartingTimer)
                    ArmStartingTimerLocked();
                var token = cts.Token;
                _acceptTask = Task.Run(() => AcceptLoopAsync(listener, token));
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"WudfHidTapReceiver failed to bind loopback listener: {ex.Message}", "WudfHidTapReceiver");
                SetStatusLocked(WudfTapStatus.Failed, "listen_failed");
                return false;
            }
        }
    }

    public WudfInjectResult StartAndInject(
        int hostPid,
        WudfTapTargetConfig target,
        Func<int, int, string, WudfInjectResult>? injector = null,
        Action<int>? disarmConfig = null) =>
        StartAndInject(hostPid, [target], injector, disarmConfig);

    public WudfInjectResult StartAndInject(
        int hostPid,
        IReadOnlyList<WudfTapTargetConfig> targets,
        Func<int, int, string, WudfInjectResult>? injector = null,
        Action<int>? disarmConfig = null)
    {
        if (!StartServerCore(targets, sessionToken: null, armStartingTimer: false))
            return new(WudfInjectResultKind.Failed, "listen_failed");

        var result = (injector ?? WudfHostInjector.EnsureInjected)(hostPid, ListenPort, _sessionToken);
        if (!result.Succeeded)
        {
            Stop();
            if (result.Reason == "remote_load_timeout")
            {
                (disarmConfig ?? WudfHostInjector.TryDisarmRuntimeConfig)(hostPid);
            }
            SetStatus(
                result.Kind == WudfInjectResultKind.Skipped ? WudfTapStatus.Unavailable : WudfTapStatus.Failed,
                result.Reason);
            return result;
        }

        lock (_lock)
        {
            if (_status == WudfTapStatus.Starting && !_isAuthenticated)
            {
                _pendingHostPid = hostPid;
                _pendingDisarmConfig = disarmConfig;
                ArmStartingTimerLocked();
            }
        }
        return result;
    }

    public void RemoveTarget(ulong address)
    {
        WudfTapTargetConfig[] snapshot;
        StreamWriter? writer;
        List<(ulong Address, RemoteButton Button, bool IsDown, bool IsKeyboard)> releases;
        lock (_lock)
        {
            if (!_targets.Remove(address)) return;
            foreach (var pair in _addressesBySourceKey.Where(p => p.Value == address).ToArray())
                _addressesBySourceKey.Remove(pair.Key);
            releases = ReleaseHeldStateLocked(address);
            snapshot = [.. _targets.Values];
            writer = _isAuthenticated ? _writer : null;
        }
        DispatchForcedReleases(releases, "target_removed");
        HogpReleaseAllRequested?.Invoke(address);
        if (writer != null)
        {
            if (snapshot.Length == 0) SendDisable(writer);
            else SendEnable(writer, snapshot);
        }
    }

    /// <summary>
    /// Replaces the complete target set for this host PID. Sends <c>enable</c> when membership,
    /// layout, or observe-only mode changes, or <c>disable</c> when no targets remain.
    /// </summary>
    public void UpdateTargets(IReadOnlyList<WudfTapTargetConfig> targets)
    {
        StreamWriter? writer;
        bool membershipChanged;
        WudfTapTargetConfig[] snapshot;
        ulong[] removedAddresses;
        var releases = new List<(ulong Address, RemoteButton Button, bool IsDown, bool IsKeyboard)>();
        lock (_lock)
        {
            var newAddresses = targets.Select(t => t.BluetoothAddress).ToHashSet();
            removedAddresses = _targets.Keys.Where(a => !newAddresses.Contains(a)).ToArray();
            membershipChanged = targets.Count != _targets.Count ||
                targets.Any(t => !_targets.TryGetValue(t.BluetoothAddress, out var existing) ||
                                 !string.Equals(existing.SourceKey, t.SourceKey, StringComparison.OrdinalIgnoreCase) ||
                                 existing.ExclusiveSourceVerified != t.ExclusiveSourceVerified ||
                                 existing.HogpLayout != t.HogpLayout ||
                                 existing.ObserveOnly != t.ObserveOnly ||
                                 existing.NonManaged?.Signature != t.NonManaged?.Signature);
            _targets.Clear();
            _addressesBySourceKey.Clear();
            foreach (var t in targets)
            {
                _targets[t.BluetoothAddress] = t;
                _addressesBySourceKey[t.SourceKey] = t.BluetoothAddress;
            }
            _hasAuthoritativeTargets = true;
            foreach (ulong removedAddr in removedAddresses)
                releases.AddRange(ReleaseHeldStateLocked(removedAddr));
            snapshot = [.. _targets.Values];
            writer = _isAuthenticated ? _writer : null;
        }

        DispatchForcedReleases(releases, "targets_updated");
        foreach (ulong removedAddr in removedAddresses)
            HogpReleaseAllRequested?.Invoke(removedAddr);

        if (writer == null || !membershipChanged) return;
        if (snapshot.Length == 0) SendDisable(writer);
        else SendEnable(writer, snapshot);
    }

    private List<(ulong Address, RemoteButton Button, bool IsDown, bool IsKeyboard)> ReleaseHeldStateLocked(ulong address)
    {
        var releases = new List<(ulong, RemoteButton, bool, bool)>();
        if (_activeKeyboardUsages.Remove(address, out var usages) && usages.Count > 0)
        {
            IRemoteDefinition? definition = null;
            try { definition = DefinitionResolver?.Invoke(address); }
            catch (Exception ex) { AppLogger.Warn($"WudfHidTapReceiver definition resolver failed for 0x{address:X12}: {ex.Message}", "WudfHidTapReceiver"); }

            foreach (byte usage in usages)
            {
                var btn = MapKeyboardButton(definition, address, usage);
                if (btn != RemoteButton.None) releases.Add((address, btn, false, true));
            }
        }
        if (_activeConsumerUsage.Remove(address, out ushort consumer) && consumer != 0)
        {
            var btn = HidKeyboardUsageMap.MapConsumerUsage(consumer);
            if (btn != RemoteButton.None) releases.Add((address, btn, false, false));
        }
        return releases;
    }

    private void DispatchForcedReleases(List<(ulong Address, RemoteButton Button, bool IsDown, bool IsKeyboard)> releases, string reason)
    {
        foreach (var (address, btn, _, isKeyboard) in releases)
        {
            ForcedButtonReleaseRequested?.Invoke(address, btn, isKeyboard, reason);
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            StopLocked();
        }
    }

    private void StopLocked(WudfTapStatus finalStatus = WudfTapStatus.Idle, string finalReason = "stopped")
    {
        _leaseTimer?.Dispose();
        _leaseTimer = null;
        DisarmStartingTimerLocked();
        _pendingHostPid = 0;
        _pendingDisarmConfig = null;

        if (_writer != null && _isAuthenticated)
        {
            SendDisable(_writer);
        }

        try { _cts?.Cancel(); } catch { }
        try { _client?.Close(); } catch { }
        try { _listener?.Stop(); } catch { }
        _writer?.Dispose();
        _writer = null;
        _client = null;
        _listener = null;
        _cts?.Dispose();
        _cts = null;
        _isAuthenticated = false;
        _hookInstalled = false;
        _hogpHookState = "idle";
        _sourceEntryStatus = "unknown";
        _lastConnectSource = "unknown";
        _lastHogpHeartbeatSummary = string.Empty;
        _hostPid = 0;
        _lastReloadRequestMs = 0;
        _targets.Clear();
        _addressesBySourceKey.Clear();
        _hasAuthoritativeTargets = false;
        _activeKeyboardUsages.Clear();
        _activeConsumerUsage.Clear();
        ListenPort = 0;
        SetStatusLocked(finalStatus, finalReason);
    }

    private void SetStatus(WudfTapStatus status, string reason)
    {
        lock (_lock) SetStatusLocked(status, reason);
    }

    private void ArmStartingTimerLocked()
    {
        DisarmStartingTimerLocked();
        var timeout = StartingTimeout;
        if (timeout <= TimeSpan.Zero) return;
        long generation = ++_startGeneration;
        _startingTimer = new Timer(_ => OnStartingTimeout(generation), null, timeout, Timeout.InfiniteTimeSpan);
    }

    private void DisarmStartingTimerLocked()
    {
        _startGeneration++;
        _startingTimer?.Dispose();
        _startingTimer = null;
    }

    private void OnStartingTimeout(long generation)
    {
        int pendingHostPid = 0;
        Action<int>? pendingDisarm = null;
        lock (_lock)
        {
            if (generation != _startGeneration || _status != WudfTapStatus.Starting || _isAuthenticated)
                return;

            AppLogger.Warn(
                $"WUDFHost Gadget did not connect within {(int)StartingTimeout.TotalSeconds}s; failing injection (reason=gadget_connect_timeout)",
                "WudfHidTapReceiver");
            pendingHostPid = _pendingHostPid;
            pendingDisarm = _pendingDisarmConfig;
            StopLocked(WudfTapStatus.Failed, "gadget_connect_timeout");
        }

        if (pendingHostPid > 0)
        {
            try { (pendingDisarm ?? WudfHostInjector.TryDisarmRuntimeConfig)(pendingHostPid); }
            catch (Exception ex) { AppLogger.Warn($"WudfHidTapReceiver failed to disarm timed-out host PID {pendingHostPid}: {ex.Message}", "WudfHidTapReceiver"); }
        }
    }

    private void SetStatusLocked(WudfTapStatus status, string reason)
    {
        _lastReason = reason;
        if (_status == status) return;
        _status = status;
        if (status != WudfTapStatus.Starting)
            DisarmStartingTimerLocked();
        var handler = StatusChanged;
        if (handler != null)
        {
            _statusDispatchChain = _statusDispatchChain.ContinueWith(
                _ =>
                {
                    try { handler(status, reason); }
                    catch (Exception ex) { AppLogger.Warn($"WudfHidTapReceiver StatusChanged handler error: {ex.Message}", "WudfHidTapReceiver"); }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                client.NoDelay = true;

                lock (_lock)
                {
                    if (ct.IsCancellationRequested)
                    {
                        client.Close();
                        return;
                    }
                    _writer?.Dispose();
                    _client?.Close();
                    _client = client;
                    _writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                    _isAuthenticated = false;
                }

                await ReadClientLoopAsync(client, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException ex) when (ct.IsCancellationRequested || ex.SocketErrorCode == SocketError.OperationAborted) { }
        catch (Exception ex)
        {
            AppLogger.Warn($"WudfHidTapReceiver accept loop error: {ex.Message}", "WudfHidTapReceiver");
        }
    }

    private async Task ReadClientLoopAsync(TcpClient client, CancellationToken ct)
    {
        using var reader = new StreamReader(client.GetStream(), Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        DateTime authDeadlineUtc = DateTime.UtcNow + AuthHandshakeTimeout;
        try
        {
            while (!ct.IsCancellationRequested && client.Connected)
            {
                string? line;
                if (!_isAuthenticated && AuthHandshakeTimeout > TimeSpan.Zero)
                {
                    TimeSpan remaining = authDeadlineUtc - DateTime.UtcNow;
                    if (remaining <= TimeSpan.Zero)
                    {
                        AppLogger.Warn($"WudfHidTapReceiver closed unauthenticated loopback connection after {(int)AuthHandshakeTimeout.TotalMilliseconds}ms without handshake", "WudfHidTapReceiver");
                        try { client.Close(); } catch { }
                        break;
                    }

                    using var authCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    authCts.CancelAfter(remaining);
                    try
                    {
                        line = await reader.ReadLineAsync(authCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        AppLogger.Warn($"WudfHidTapReceiver closed unauthenticated loopback connection after {(int)AuthHandshakeTimeout.TotalMilliseconds}ms without handshake", "WudfHidTapReceiver");
                        try { client.Close(); } catch { }
                        break;
                    }
                }
                else
                {
                    line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                }

                if (line == null) break;
                if (line.Length > 65536) break;

                HandleIncomingLine(line, client);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            var releases = new List<(ulong Address, RemoteButton Button, bool IsDown, bool IsKeyboard)>();
            var addresses = new List<ulong>();

            lock (_lock)
            {
                if (ReferenceEquals(_client, client))
                {
                    bool wasAuthenticated = _isAuthenticated;
                    _leaseTimer?.Dispose();
                    _leaseTimer = null;
                    _isAuthenticated = false;
                    _hookInstalled = false;
                    if (wasAuthenticated)
                    {
                        addresses.AddRange(_targets.Keys);
                        foreach (ulong address in _activeKeyboardUsages.Keys.Concat(_activeConsumerUsage.Keys).Distinct().ToArray())
                            releases.AddRange(ReleaseHeldStateLocked(address));
                        if (!ct.IsCancellationRequested)
                        {
                            SetStatusLocked(WudfTapStatus.Disconnected, "client_disconnected");
                        }
                    }
                }
            }

            DispatchForcedReleases(releases, "client_disconnected");
            foreach (ulong address in addresses) HogpReleaseAllRequested?.Invoke(address);
        }
    }

    private void HandleIncomingLine(string line, TcpClient client)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            AppLogger.Warn($"WudfHidTapReceiver ignored malformed JSON line (len={line.Length}): {ex.Message}", "WudfHidTapReceiver");
            return;
        }

        string? kind = null;
        try
        {
            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !TryGetString(root, "kind", out kind))
                    return;

                if (kind == "ready")
                {
                    HandleReady(root, client);
                    return;
                }

                lock (_lock)
                {
                    if (!_isAuthenticated || !ReferenceEquals(_client, client))
                        return;
                }

                switch (kind)
                {
                    case "copy_candidate":
                        HandleCopyCandidate(root);
                        break;
                    case "keyboard_report":
                        HandleKeyboardReport(root);
                        break;
                    case "consumer_report":
                        HandleConsumerReport(root);
                        break;
                    case "raw_copy_report":
                        HandleRawCopyReport(root);
                        break;
                    case "hogp_report":
                        HandleHogpReport(root);
                        break;
                    case "control_ack":
                        HandleControlAck(root, client);
                        break;
                    case "heartbeat":
                        string heartbeatSummary = FormatHogpHeartbeat(root);
                        bool shouldLogHeartbeat;
                        lock (_lock)
                        {
                            if (TryGetString(root, "hogp_hook_state", out string? hs) && !string.IsNullOrEmpty(hs))
                            {
                                _hogpHookState = hs;
                            }
                            shouldLogHeartbeat = !string.Equals(heartbeatSummary, _lastHogpHeartbeatSummary, StringComparison.Ordinal);
                            if (shouldLogHeartbeat)
                            {
                                _lastHogpHeartbeatSummary = heartbeatSummary;
                            }
                        }
                        if (shouldLogHeartbeat)
                        {
                            AppLogger.Info($"WUDFHost Gadget heartbeat: {heartbeatSummary}", "WudfHidTapReceiver");
                        }
                        break;
                    case "error":
                        string code = TryGetString(root, "code", out string? errCode) ? errCode : "unknown";
                        string errDetail = TryGetString(root, "detail", out string? d) ? d : string.Empty;
                        AppLogger.Warn($"WUDFHost Gadget reported error: code={code}" + (string.IsNullOrEmpty(errDetail) ? string.Empty : $", detail={errDetail}"), "WudfHidTapReceiver");
                        break;
                    case "intercept_expired":
                        HandleInterceptExpired(root, client);
                        break;
                    case "hogp_hook_stalled":
                        HandleHogpHookStalled(root);
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            string preview = line.Length > 160 ? line[..160] + "..." : line;
            AppLogger.Warn($"WudfHidTapReceiver ignored invalid message (kind={kind ?? "unknown"}, error={ex.GetType().Name}: {ex.Message}, preview={preview})", "WudfHidTapReceiver");
        }
    }

    private void HandleReady(JsonElement root, TcpClient client)
    {
        string providedToken = TryGetString(root, "token", out string? tok) ? tok : string.Empty;
        if (!TokenMatches(_sessionToken, providedToken))
        {
            AppLogger.Warn("WudfHidTapReceiver rejected client with invalid session token", "WudfHidTapReceiver");
            try { client.Close(); } catch { }
            return;
        }

        if (!TryGetInt32(root, "protocol", out int protocol) || protocol != WudfGadgetScript.InterceptProtocolVersion)
        {
            AppLogger.Warn($"WudfHidTapReceiver rejected protocol mismatch: got={(TryGetInt32(root, "protocol", out int p) ? p.ToString() : "invalid")}, expected={WudfGadgetScript.InterceptProtocolVersion}", "WudfHidTapReceiver");
            try { client.Close(); } catch { }
            return;
        }

        bool hookInstalled = TryGetBoolean(root, "hook_installed", out bool hi) && hi;
        string hogpState = TryGetString(root, "hogp_hook_state", out string? hs) ? hs : "idle";
        string sourceEntryStatus = TryGetString(root, "source_entry_status", out string? ses) && !string.IsNullOrEmpty(ses)
            ? ses
            : "unknown";
        string connectSource = TryGetString(root, "connect_source", out string? cs) && !string.IsNullOrEmpty(cs)
            ? cs
            : "unknown";
        string configPollError = TryGetString(root, "config_poll_error", out string? cpe) ? cpe : string.Empty;
        int remotePid = TryGetInt32(root, "pid", out int pid) ? pid : 0;

        WudfTapTargetConfig[] targets;
        StreamWriter? writer;
        lock (_lock)
        {
            if (!ReferenceEquals(_client, client))
                return;
            _isAuthenticated = true;
            _hookInstalled = hookInstalled;
            _hogpHookState = hogpState;
            _sourceEntryStatus = sourceEntryStatus;
            _lastConnectSource = connectSource;
            _hostPid = remotePid;
            _lastHogpHeartbeatSummary = string.Empty;
            targets = [.. _targets.Values];
            writer = _writer;
            SetStatusLocked(hookInstalled ? WudfTapStatus.Connected : WudfTapStatus.Failed, hookInstalled ? "ready" : "hook_not_installed");
            _leaseTimer?.Dispose();
            _leaseTimer = null;
            if (hookInstalled)
            {
                _leaseTimer = new Timer(_ => SendRenew(), null, LeaseRenewIntervalMs, LeaseRenewIntervalMs);
            }
        }

        string pollErrSuffix = string.IsNullOrEmpty(configPollError) ? string.Empty : $", configPollError={configPollError}";
        AppLogger.Info($"WudfHidTapReceiver authenticated WUDFHost PID={remotePid}, hookInstalled={hookInstalled}, hogpState={hogpState}, sourceEntryStatus={sourceEntryStatus}, connectSource={connectSource}{pollErrSuffix}", "WudfHidTapReceiver");

        if (hookInstalled && targets.Length > 0 && writer != null)
        {
            SendEnable(writer, targets);
        }
    }

    private void HandleHogpHookStalled(JsonElement root)
    {
        int hostPid;
        int listenPort;
        string sessionToken;
        long nonce;
        lock (_lock)
        {
            hostPid = _hostPid;
            listenPort = ListenPort;
            if (hostPid <= 0 || listenPort <= 0) return;
            long now = Environment.TickCount64;
            if (_lastReloadRequestMs != 0 && now - _lastReloadRequestMs < HogpReloadThrottleMs) return;
            _lastReloadRequestMs = now;
            nonce = ++_reloadNonce;
            sessionToken = _sessionToken;
        }

        string reason = TryGetString(root, "reason", out var r) ? r : "unknown";
        string evidence = TryGetInt32(root, "mac_matches", out int macMatches) ? $", mac_matches={macMatches}" : string.Empty;
        if (TryGetInt32(root, "mac_mismatches", out int macMismatches)) evidence += $", mac_mismatches={macMismatches}";
        if (TryGetInt32(root, "target_copy_matches", out int copyMatches)) evidence += $", target_copy_matches={copyMatches}";
        if (TryGetInt32(root, "ms_since_target_match", out int msSinceMatch)) evidence += $", ms_since_target_match={msSinceMatch}";
        if (TryGetInt32(root, "ms_since_enable", out int msSinceEnable)) evidence += $", ms_since_enable={msSinceEnable}";
        AppLogger.Info($"WUDFHost Gadget HOGP hook stalled (reason={reason}{evidence}); staging script reload for PID {hostPid}, nonce={nonce}", "WudfHidTapReceiver");
        var handler = ScriptReloadHandler ?? ((int p, int port, string token, long nonce) =>
            WudfHostInjector.EnsureInjected(p, port, token, nonce));
        _ = Task.Run(() =>
        {
            try
            {
                var result = handler(hostPid, listenPort, sessionToken, nonce);
                AppLogger.Info($"WUDFHost Gadget script reload finished: kind={result.Kind}, reason={result.Reason}, nonce={nonce}", "WudfHidTapReceiver");
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"WUDFHost Gadget script reload failed: {ex.Message}", "WudfHidTapReceiver");
            }
        });
    }

    private static void SendEnable(StreamWriter writer, IReadOnlyList<WudfTapTargetConfig> targets)
    {
        if (targets.Count == 0) return;

        object? hogpLayoutPayload = null;
        foreach (var target in targets)
        {
            if (target.HogpLayout is { } layout)
            {
                hogpLayoutPayload = new
                {
                    rva = layout.OnReportValueChangedRva,
                    address_offset = layout.AddressOffset
                };
                break;
            }
        }

        SendJsonSafe(writer, new
        {
            kind = "intercept_control",
            action = "enable",
            protocol = WudfGadgetScript.InterceptProtocolVersion,
            lease_ms = DefaultLeaseMs,
            hogp_layout = hogpLayoutPayload,
            targets = targets.Select(t => new
            {
                selected_key = t.SourceKey,
                mac_hex = Convert.ToHexString(WudfHostLocator.ToReversedMacBytes(t.BluetoothAddress)).ToLowerInvariant(),
                exclusive_source_verified = t.ExclusiveSourceVerified,
                observe_only = t.ObserveOnly,
                // Serialize as int[] instead of byte[]: System.Text.Json encodes byte[] as Base64.
                non_managed_report_ids = t.NonManaged is null ? [] : t.NonManaged.CopyReportIds.Select(v => (int)v).ToArray(),
                non_managed_hogp_lengths = t.NonManaged?.HogpReportLengths.ToArray() ?? [],
                non_managed_hogp_excluded_first_bytes = t.NonManaged?.HogpExcludedFirstBytes is null
                    ? [] : t.NonManaged.HogpExcludedFirstBytes.Select(v => (int)v).ToArray(),
                managed_keyboard_usages = t.NonManaged?.ManagedKeyboardUsages is null
                    ? [] : t.NonManaged.ManagedKeyboardUsages.Select(v => (int)v).ToArray()
            }).ToArray()
        });
    }

    private static void SendDisable(StreamWriter writer)
    {
        SendJsonSafe(writer, new
        {
            kind = "intercept_control",
            action = "disable",
            protocol = WudfGadgetScript.InterceptProtocolVersion
        });
    }

    private ulong ResolveAddress(string? sourceKey)
    {
        if (string.IsNullOrEmpty(sourceKey)) return 0;
        lock (_lock) return _addressesBySourceKey.TryGetValue(sourceKey, out ulong address) ? address : 0;
    }

    private void HandleControlAck(JsonElement root, TcpClient client)
    {
        if (!TryGetString(root, "action", out string? action) || action != "enable")
            return;

        string? detail = TryGetString(root, "detail", out string? d) && !string.IsNullOrEmpty(d) ? d : null;
        bool accepted = TryGetBoolean(root, "accepted", out bool acc) && acc;
        AppLogger.Info($"WUDFHost Gadget enable ack: accepted={accepted}, hogpState={detail ?? "unchanged"}", "WudfHidTapReceiver");

        bool reEnabled = false;
        string hogpState;
        lock (_lock)
        {
            if (!ReferenceEquals(_client, client) || !_isAuthenticated)
                return;

            if (detail != null)
            {
                _hogpHookState = detail;
            }

            hogpState = _hogpHookState;
            if (accepted && (!_hookInstalled || _status != WudfTapStatus.Connected))
            {
                _hookInstalled = true;
                _leaseTimer ??= new Timer(_ => SendRenew(), null, LeaseRenewIntervalMs, LeaseRenewIntervalMs);
                SetStatusLocked(WudfTapStatus.Connected, "re_enabled");
                reEnabled = true;
            }
        }

        if (reEnabled)
        {
            AppLogger.Info($"WUDFHost Gadget interception re-enabled (hogpState={hogpState})", "WudfHidTapReceiver");
        }
    }

    private void HandleInterceptExpired(JsonElement root, TcpClient client)
    {
        string expReason = TryGetString(root, "reason", out string? r) ? r : "lease_timeout";
        AppLogger.Warn($"WUDFHost Gadget interception lease expired (reason={expReason}); releasing active keys and requesting re-enable", "WudfHidTapReceiver");

        var releases = new List<(ulong Address, RemoteButton Button, bool IsDown, bool IsKeyboard)>();
        var addresses = new List<ulong>();
        StreamWriter? writer = null;
        WudfTapTargetConfig[] targets;

        lock (_lock)
        {
            if (!ReferenceEquals(_client, client))
                return;

            _leaseTimer?.Dispose();
            _leaseTimer = null;
            _hookInstalled = false;
            addresses.AddRange(_targets.Keys);
            writer = _isAuthenticated ? _writer : null;
            targets = [.. _targets.Values];
            foreach (ulong address in _activeKeyboardUsages.Keys.Concat(_activeConsumerUsage.Keys).Distinct().ToArray())
                releases.AddRange(ReleaseHeldStateLocked(address));
            SetStatusLocked(WudfTapStatus.Disconnected, $"intercept_expired:{expReason}");
        }

        DispatchForcedReleases(releases, $"intercept_expired:{expReason}");
        foreach (ulong address in addresses) HogpReleaseAllRequested?.Invoke(address);

        if (writer != null && targets.Length > 0)
        {
            SendEnable(writer, targets);
        }
    }

    private void SendRenew()
    {
        StreamWriter? writer;
        lock (_lock)
        {
            if (!_isAuthenticated || !_hookInstalled || _writer == null)
                return;
            writer = _writer;
        }

        SendJsonSafe(writer, new
        {
            kind = "intercept_control",
            action = "renew",
            protocol = WudfGadgetScript.InterceptProtocolVersion,
            lease_ms = DefaultLeaseMs
        });
    }

    private void HandleCopyCandidate(JsonElement root)
    {
        string? handle = TryGetString(root, "handle", out string? h) ? h : null;
        int epoch = TryGetInt32(root, "epoch", out int e) ? e : 0;
        string? sourceKey = TryGetString(root, "source_key", out string? sk) ? sk : null;

        bool accept = false;
        StreamWriter? writer;
        lock (_lock)
        {
            writer = _writer;
            if (!string.IsNullOrEmpty(handle) && epoch > 0 && !string.IsNullOrEmpty(sourceKey))
            {
                accept = _addressesBySourceKey.ContainsKey(sourceKey);
            }
        }

        if (writer != null && !string.IsNullOrEmpty(handle) && epoch > 0)
        {
            SendJsonSafe(writer, new
            {
                kind = "intercept_control",
                action = accept ? "bind_copy_handle" : "reject_copy_handle",
                protocol = WudfGadgetScript.InterceptProtocolVersion,
                handle,
                epoch
            });
            AppLogger.Info($"WudfHidTapReceiver copy candidate {(accept ? "bound" : "rejected")}: handle={handle}, epoch={epoch}", "WudfHidTapReceiver");
        }
    }

    private void HandleKeyboardReport(JsonElement root)
    {
        if (!TryGetString(root, "raw", out string? rawHex) || rawHex.Length != HidKeyboardUsageMap.KeyboardReportLength * 2)
            return;

        byte[] report;
        try { report = Convert.FromHexString(rawHex); }
        catch (FormatException) { return; }

        bool intercepted = TryGetBoolean(root, "intercepted", out bool ic) && ic;
        bool nonManaged = TryGetBoolean(root, "non_managed", out bool nm) && nm;
        ulong address = ResolveAddress(TryGetString(root, "source_key", out string? sk) ? sk : null);
        if (address != 0)
        {
            RawEventReceived?.Invoke(new WudfTapRawEvent(address, "keyboard_report", rawHex, report.Length, intercepted));
        }

        // Non-managed keyboard usages (e.g. T1 OK/arrows/rear QWERTY) pass through to Windows
        // untouched: log the raw diagnostic but never decode or dispatch them to the app.
        if (nonManaged) return;

        if (!HidKeyboardUsageMap.TryReadKeyboardUsages(report, out var currentUsages))
            return;

        IRemoteDefinition? definition = null;
        try { definition = DefinitionResolver?.Invoke(address); }
        catch (Exception ex) { AppLogger.Warn($"WudfHidTapReceiver definition resolver failed for 0x{address:X12}: {ex.Message}", "WudfHidTapReceiver"); }

        var transitions = new List<(RemoteButton Button, bool IsDown)>();
        lock (_lock)
        {
            // The Hook zeroes every report from configured targets and forwards the raw bytes;
            // dispatch all decoded keyboard usages and let the app resolve mappings/passthrough.
            if (address == 0 || !_targets.ContainsKey(address)) return;
            if (!_activeKeyboardUsages.TryGetValue(address, out var active))
            {
                active = [];
                _activeKeyboardUsages[address] = active;
            }

            foreach (byte prev in active)
            {
                if (!currentUsages.Contains(prev))
                {
                    var btn = MapKeyboardButton(definition, address, prev);
                    if (btn != RemoteButton.None) transitions.Add((btn, false));
                }
            }
            foreach (byte cur in currentUsages)
            {
                if (!active.Contains(cur))
                {
                    var btn = MapKeyboardButton(definition, address, cur);
                    if (btn != RemoteButton.None) transitions.Add((btn, true));
                }
            }

            active.Clear();
            foreach (byte cur in currentUsages) active.Add(cur);
        }

        foreach (var (btn, isDown) in transitions)
        {
            AppLogger.Info($"WUDFHost keyboard event: {btn} {(isDown ? "Down" : "Up")} (intercepted={intercepted}, raw={rawHex}, addr=0x{address:X12})", "WudfHidTapReceiver");
            KeyboardButtonEvent?.Invoke(address, btn, isDown, intercepted);
        }
    }

    private static RemoteButton MapKeyboardButton(IRemoteDefinition? definition, ulong address, byte usage)
    {
        if (definition is not null)
            return HidKeyboardUsageMap.MapKeyboardUsage(definition, usage);
        return address != 0
            ? HidKeyboardUsageMap.MapKeyboardUsageWithVendorFallback(usage)
            : HidKeyboardUsageMap.MapKeyboardUsage(usage);
    }

    private void HandleConsumerReport(JsonElement root)
    {
        if (!TryGetString(root, "raw", out string? rawHex) || rawHex.Length != HidKeyboardUsageMap.ConsumerReportLength * 2)
            return;

        byte[] report;
        try { report = Convert.FromHexString(rawHex); }
        catch (FormatException) { return; }

        if (!HidKeyboardUsageMap.TryReadConsumerUsage(report, out ushort usage))
            return;

        bool intercepted = TryGetBoolean(root, "intercepted", out bool ic) && ic;
        bool nonManaged = TryGetBoolean(root, "non_managed", out bool nm) && nm;
        ulong address = ResolveAddress(TryGetString(root, "source_key", out string? sk) ? sk : null);
        if (address != 0)
        {
            RawEventReceived?.Invoke(new WudfTapRawEvent(address, "consumer_report", rawHex, report.Length, intercepted));
        }

        if (nonManaged) return;

        var transitions = new List<(RemoteButton Button, bool IsDown)>();
        lock (_lock)
        {
            if (address == 0 || !_targets.TryGetValue(address, out _)) return;
            _activeConsumerUsage.TryGetValue(address, out ushort activeUsage);

            if (activeUsage != 0 && activeUsage != usage)
            {
                var prevBtn = HidKeyboardUsageMap.MapConsumerUsage(activeUsage);
                if (prevBtn != RemoteButton.None) transitions.Add((prevBtn, false));
                activeUsage = 0;
            }
            if (usage != 0 && activeUsage != usage)
            {
                var curBtn = HidKeyboardUsageMap.MapConsumerUsage(usage);
                if (curBtn != RemoteButton.None)
                {
                    activeUsage = usage;
                    transitions.Add((curBtn, true));
                }
            }
            if (activeUsage == 0) _activeConsumerUsage.Remove(address);
            else _activeConsumerUsage[address] = activeUsage;
        }

        foreach (var (btn, isDown) in transitions)
        {
            AppLogger.Info($"WUDFHost consumer event: {btn} {(isDown ? "Down" : "Up")} (usage=0x{usage:X4}, intercepted={intercepted}, raw={rawHex}, addr=0x{address:X12})", "WudfHidTapReceiver");
            ConsumerButtonEvent?.Invoke(address, btn, isDown, intercepted);
        }
    }

    /// <summary>
    /// Forwards non-9/3-byte zeroed Hook copy reports (e.g. G9N9N indexed Consumer frames)
    /// to the protocol decoder via HogpReportReceived instead of the generic usage table.
    /// </summary>
    private void HandleRawCopyReport(JsonElement root)
    {
        if (!TryGetString(root, "raw", out string? rawHex) || rawHex.Length == 0 || rawHex.Length % 2 != 0)
            return;

        byte[] report;
        try { report = Convert.FromHexString(rawHex); }
        catch (FormatException) { return; }
        if (report.Length > 64) return;

        ulong address = ResolveAddress(TryGetString(root, "source_key", out string? sk) ? sk : null);
        if (address == 0 || !HasTarget(address)) return;

        bool intercepted = TryGetBoolean(root, "intercepted", out bool ic) && ic;
        bool nonManaged = TryGetBoolean(root, "non_managed", out bool pt) && pt;
        RawEventReceived?.Invoke(new WudfTapRawEvent(address, "raw_copy_report", rawHex, report.Length, intercepted));
        if (nonManaged) return;
        HogpReportReceived?.Invoke(address, report);
    }

    private void HandleHogpReport(JsonElement root)
    {
        if (!TryGetString(root, "raw", out string? rawHex) || rawHex.Length == 0 || rawHex.Length % 2 != 0)
            return;

        byte[] report;
        try { report = Convert.FromHexString(rawHex); }
        catch (FormatException) { return; }
        if (report.Length > 64) return;

        ulong address = ResolveAddress(TryGetString(root, "source_key", out string? sk) ? sk : null);
        if (address == 0 || !HasTarget(address)) return;

        bool intercepted = TryGetBoolean(root, "intercepted", out bool ic) && ic;
        bool nonManaged = TryGetBoolean(root, "non_managed", out bool pt) && pt;
        if (!nonManaged)
        {
            AppLogger.Info($"WUDFHost HOGP report: len={report.Length}, intercepted={intercepted}, raw={rawHex}, addr=0x{address:X12}", "WudfHidTapReceiver");
        }
        RawEventReceived?.Invoke(new WudfTapRawEvent(address, "hogp_report", rawHex, report.Length, intercepted));
        if (nonManaged) return;
        HogpReportReceived?.Invoke(address, report);
    }

    internal static string FormatHogpHeartbeat(JsonElement root)
    {
        string state = TryGetString(root, "hogp_hook_state", out var s) ? s : "unknown";
        int targetCount = TryGetInt32(root, "target_count", out var tc) ? tc : 0;
        int copyNonManaged = root.TryGetProperty("copy_health", out var copyHealth) &&
                             copyHealth.ValueKind == JsonValueKind.Object &&
                             TryGetInt32(copyHealth, "non_managed_reports", out var cnm) ? cnm : 0;
        string copySummary = copyNonManaged > 0 ? $", copyNonManaged={copyNonManaged}" : string.Empty;
        if (!root.TryGetProperty("hogp_diag", out var diag) || diag.ValueKind != JsonValueKind.Object)
            return $"hogpState={state}, targets={targetCount}{copySummary}";

        int calls = TryGetInt32(diag, "calls", out var c) ? c : 0;
        int matches = TryGetInt32(diag, "mac_matches", out var m) ? m : 0;
        int mismatches = TryGetInt32(diag, "mac_mismatches", out var mm) ? mm : 0;
        int bufferFailures = TryGetInt32(diag, "buffer_failures", out var bf) ? bf : 0;
        int emitted = TryGetInt32(diag, "reports_emitted", out var re) ? re : 0;
        int nonManaged = TryGetInt32(diag, "non_managed_reports", out var nm) ? nm : 0;
        string firstMac = TryGetString(diag, "first_mac", out var fm) ? fm : string.Empty;
        string firstRaw = TryGetString(diag, "first_raw", out var fr) ? fr : string.Empty;
        string firstError = TryGetString(diag, "first_error", out var fe) ? fe : string.Empty;

        return $"hogpState={state}, targets={targetCount}, calls={calls}, macMatches={matches}, macMismatches={mismatches}, " +
               $"bufferFailures={bufferFailures}, reports={emitted}" +
               (nonManaged > 0 ? $", nonManaged={nonManaged}" : string.Empty) +
               copySummary +
               (string.IsNullOrEmpty(firstMac) ? string.Empty : $", firstMac={firstMac}") +
               (string.IsNullOrEmpty(firstRaw) ? string.Empty : $", firstRaw={firstRaw}") +
               (string.IsNullOrEmpty(firstError) ? string.Empty : $", firstError={firstError}");
    }

    private static bool TryGetString(JsonElement root, string name, out string value)
    {
        value = string.Empty;
        if (!root.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String)
            return false;
        value = prop.GetString() ?? string.Empty;
        return true;
    }

    private static bool TryGetInt32(JsonElement root, string name, out int value)
    {
        value = 0;
        return root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out value);
    }

    private static bool TryGetBoolean(JsonElement root, string name, out bool value)
    {
        value = false;
        if (!root.TryGetProperty(name, out var prop))
            return false;
        if (prop.ValueKind == JsonValueKind.True) { value = true; return true; }
        if (prop.ValueKind == JsonValueKind.False) { value = false; return true; }
        return false;
    }

    private static bool TokenMatches(string expected, string actual)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(actual))
            return false;
        byte[] a = Encoding.UTF8.GetBytes(expected);
        byte[] b = Encoding.UTF8.GetBytes(actual);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static void SendJsonSafe(StreamWriter writer, object payload)
    {
        try
        {
            string line = JsonSerializer.Serialize(payload);
            lock (writer)
            {
                writer.WriteLine(line);
            }
        }
        catch { }
    }

    public void Dispose()
    {
        Stop();
    }
}
