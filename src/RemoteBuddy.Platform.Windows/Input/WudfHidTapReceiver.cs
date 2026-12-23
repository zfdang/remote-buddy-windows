// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Models;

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
    byte[] SuppressedKeyboardUsages,
    ushort[] SuppressedConsumerUsages,
    HidOverGattLayout? HogpLayout = null);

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

    public event Action<ulong, RemoteButton, bool, bool>? KeyboardButtonEvent;
    public event Action<ulong, RemoteButton, bool, bool>? ConsumerButtonEvent;
    public event Action<ulong, byte[]>? HogpReportReceived;
    public event Action<ulong>? HogpReleaseAllRequested;
    public event Action<WudfTapRawEvent>? RawEventReceived;
    public event Action<WudfTapStatus, string>? StatusChanged;

    private readonly object _lock = new();
    private readonly HashSet<byte> _activeKeyboardUsages = [];
    private ushort _activeConsumerUsage;
    private TcpListener? _listener;
    private TcpClient? _client;
    private StreamWriter? _writer;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private Timer? _leaseTimer;
    private WudfTapTargetConfig? _target;
    private string _sessionToken = string.Empty;
    private volatile WudfTapStatus _status = WudfTapStatus.Idle;
    private volatile bool _isAuthenticated;
    private volatile bool _hookInstalled;
    private string _hogpHookState = "idle";
    private string _sourceEntryStatus = "unknown";
    private string _lastReason = string.Empty;
    private Task _statusDispatchChain = Task.CompletedTask;

    public WudfTapStatus Status => _status;
    public bool IsActive => _status == WudfTapStatus.Connected && _isAuthenticated && _hookInstalled;
    public bool IsHogpHookReady => IsActive && string.Equals(_hogpHookState, "ready", StringComparison.OrdinalIgnoreCase);
    public string SourceEntryStatus => _sourceEntryStatus;
    public string LastReason => _lastReason;
    public int ListenPort { get; private set; }
    internal string SessionTokenForTest => _sessionToken;
    public ulong ActiveBluetoothAddress => Volatile.Read(ref _target)?.BluetoothAddress ?? 0;

    public IReadOnlyCollection<byte> ActiveSuppressedKeyboardUsages
    {
        get
        {
            var t = Volatile.Read(ref _target);
            return t != null && IsActive ? t.SuppressedKeyboardUsages : [];
        }
    }

    public IReadOnlyCollection<ushort> ActiveSuppressedConsumerUsages
    {
        get
        {
            var t = Volatile.Read(ref _target);
            return t != null && IsActive ? t.SuppressedConsumerUsages : [];
        }
    }

    public bool StartServer(WudfTapTargetConfig target, string? sessionToken = null)
    {
        lock (_lock)
        {
            StopLocked();
            _target = target;
            _sessionToken = string.IsNullOrWhiteSpace(sessionToken)
                ? Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant()
                : sessionToken;
            _isAuthenticated = false;
            _hookInstalled = false;
            _hogpHookState = "idle";
            _sourceEntryStatus = "unknown";

            try
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start(1);
                ListenPort = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _cts = new CancellationTokenSource();
                SetStatusLocked(WudfTapStatus.Starting, "listening");
                _acceptTask = Task.Run(() => AcceptLoopAsync(_listener, _cts.Token));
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
        Action<int>? disarmConfig = null)
    {
        if (!StartServer(target))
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
        }
        return result;
    }

    public void UpdateSuppressedUsages(byte[] keyboardUsages, ushort[] consumerUsages)
    {
        WudfTapTargetConfig? updated;
        StreamWriter? writer;
        lock (_lock)
        {
            if (_target == null) return;
            updated = _target with
            {
                SuppressedKeyboardUsages = keyboardUsages,
                SuppressedConsumerUsages = consumerUsages
            };
            _target = updated;
            writer = _isAuthenticated ? _writer : null;
        }

        if (writer != null)
        {
            SendJsonSafe(writer, new
            {
                kind = "intercept_control",
                action = "update_usages",
                protocol = WudfGadgetScript.InterceptProtocolVersion,
                keyboard_usages = updated.SuppressedKeyboardUsages,
                consumer_usages = updated.SuppressedConsumerUsages
            });
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            StopLocked();
        }
    }

    private void StopLocked()
    {
        _leaseTimer?.Dispose();
        _leaseTimer = null;

        if (_writer != null && _isAuthenticated)
        {
            SendJsonSafe(_writer, new
            {
                kind = "intercept_control",
                action = "disable",
                protocol = WudfGadgetScript.InterceptProtocolVersion
            });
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
        _activeKeyboardUsages.Clear();
        _activeConsumerUsage = 0;
        ListenPort = 0;
        SetStatusLocked(WudfTapStatus.Idle, "stopped");
    }

    private void SetStatus(WudfTapStatus status, string reason)
    {
        lock (_lock) SetStatusLocked(status, reason);
    }

    private void SetStatusLocked(WudfTapStatus status, string reason)
    {
        _lastReason = reason;
        if (_status == status) return;
        _status = status;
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
        try
        {
            while (!ct.IsCancellationRequested && client.Connected)
            {
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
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
            List<RemoteButton> releaseKeyboard = [];
            RemoteButton releaseConsumer = RemoteButton.None;
            ulong address = 0;

            lock (_lock)
            {
                if (ReferenceEquals(_client, client))
                {
                    _leaseTimer?.Dispose();
                    _leaseTimer = null;
                    _isAuthenticated = false;
                    _hookInstalled = false;
                    address = _target?.BluetoothAddress ?? 0;
                    foreach (byte usage in _activeKeyboardUsages)
                    {
                        var btn = HidKeyboardUsageMap.MapKeyboardUsage(usage);
                        if (btn != RemoteButton.None) releaseKeyboard.Add(btn);
                    }
                    _activeKeyboardUsages.Clear();
                    if (_activeConsumerUsage != 0)
                    {
                        releaseConsumer = HidKeyboardUsageMap.MapConsumerUsage(_activeConsumerUsage);
                        _activeConsumerUsage = 0;
                    }
                    if (!ct.IsCancellationRequested)
                    {
                        SetStatusLocked(WudfTapStatus.Disconnected, "client_disconnected");
                    }
                }
            }

            if (address != 0)
            {
                foreach (var btn in releaseKeyboard) KeyboardButtonEvent?.Invoke(address, btn, false, true);
                if (releaseConsumer != RemoteButton.None) ConsumerButtonEvent?.Invoke(address, releaseConsumer, false, true);
                HogpReleaseAllRequested?.Invoke(address);
            }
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
                    case "hogp_report":
                        HandleHogpReport(root);
                        break;
                    case "control_ack":
                        HandleControlAck(root, client);
                        break;
                    case "heartbeat":
                        if (TryGetString(root, "hogp_hook_state", out string? hs) && !string.IsNullOrEmpty(hs))
                        {
                            lock (_lock) _hogpHookState = hs;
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
        int remotePid = TryGetInt32(root, "pid", out int pid) ? pid : 0;

        WudfTapTargetConfig? target;
        StreamWriter? writer;
        lock (_lock)
        {
            if (!ReferenceEquals(_client, client))
                return;
            _isAuthenticated = true;
            _hookInstalled = hookInstalled;
            _hogpHookState = hogpState;
            _sourceEntryStatus = sourceEntryStatus;
            target = _target;
            writer = _writer;
            SetStatusLocked(hookInstalled ? WudfTapStatus.Connected : WudfTapStatus.Failed, hookInstalled ? "ready" : "hook_not_installed");
            _leaseTimer?.Dispose();
            _leaseTimer = null;
            if (hookInstalled)
            {
                _leaseTimer = new Timer(_ => SendRenew(), null, LeaseRenewIntervalMs, LeaseRenewIntervalMs);
            }
        }

        AppLogger.Info($"WudfHidTapReceiver authenticated WUDFHost PID={remotePid}, hookInstalled={hookInstalled}, hogpState={hogpState}, sourceEntryStatus={sourceEntryStatus}", "WudfHidTapReceiver");

        if (hookInstalled && target != null && writer != null)
        {
            SendEnable(writer, target);
        }
    }

    private static void SendEnable(StreamWriter writer, WudfTapTargetConfig target)
    {
        object? hogpLayoutPayload = null;
        if (target.HogpLayout is { } layout)
        {
            hogpLayoutPayload = new
            {
                rva = layout.OnReportValueChangedRva,
                address_offset = layout.AddressOffset,
                mac_bytes = WudfHostLocator.ToReversedMacBytes(target.BluetoothAddress)
            };
        }

        SendJsonSafe(writer, new
        {
            kind = "intercept_control",
            action = "enable",
            protocol = WudfGadgetScript.InterceptProtocolVersion,
            lease_ms = DefaultLeaseMs,
            selected_key = target.SourceKey,
            exclusive_source_verified = target.ExclusiveSourceVerified,
            keyboard_usages = target.SuppressedKeyboardUsages,
            consumer_usages = target.SuppressedConsumerUsages,
            hogp_layout = hogpLayoutPayload
        });
    }

    private void HandleControlAck(JsonElement root, TcpClient client)
    {
        if (!TryGetString(root, "action", out string? action) || action != "enable")
            return;

        string? detail = TryGetString(root, "detail", out string? d) && !string.IsNullOrEmpty(d) ? d : null;
        bool accepted = TryGetBoolean(root, "accepted", out bool acc) && acc;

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

        List<RemoteButton> releaseKeyboard = [];
        RemoteButton releaseConsumer = RemoteButton.None;
        ulong address = 0;
        StreamWriter? writer = null;
        WudfTapTargetConfig? target = null;

        lock (_lock)
        {
            if (!ReferenceEquals(_client, client))
                return;

            _leaseTimer?.Dispose();
            _leaseTimer = null;
            _hookInstalled = false;
            address = _target?.BluetoothAddress ?? 0;
            writer = _isAuthenticated ? _writer : null;
            target = _target;
            foreach (byte usage in _activeKeyboardUsages)
            {
                var btn = HidKeyboardUsageMap.MapKeyboardUsage(usage);
                if (btn != RemoteButton.None) releaseKeyboard.Add(btn);
            }
            _activeKeyboardUsages.Clear();
            if (_activeConsumerUsage != 0)
            {
                releaseConsumer = HidKeyboardUsageMap.MapConsumerUsage(_activeConsumerUsage);
                _activeConsumerUsage = 0;
            }
            SetStatusLocked(WudfTapStatus.Disconnected, $"intercept_expired:{expReason}");
        }

        if (address != 0)
        {
            foreach (var btn in releaseKeyboard) KeyboardButtonEvent?.Invoke(address, btn, false, true);
            if (releaseConsumer != RemoteButton.None) ConsumerButtonEvent?.Invoke(address, releaseConsumer, false, true);
            HogpReleaseAllRequested?.Invoke(address);
        }

        if (writer != null && target != null)
        {
            SendEnable(writer, target);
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
            if (_target != null && !string.IsNullOrEmpty(handle) && epoch > 0)
            {
                accept = string.Equals(sourceKey, _target.SourceKey, StringComparison.OrdinalIgnoreCase);
            }
        }

        if (writer != null && !string.IsNullOrEmpty(handle))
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
        ulong rawAddress = ActiveBluetoothAddress;
        if (rawAddress != 0)
        {
            RawEventReceived?.Invoke(new WudfTapRawEvent(rawAddress, "keyboard_report", rawHex, report.Length, intercepted));
        }

        if (!HidKeyboardUsageMap.TryReadKeyboardUsages(report, out var currentUsages))
            return;

        ulong address;
        var transitions = new List<(RemoteButton Button, bool IsDown)>();
        lock (_lock)
        {
            address = _target?.BluetoothAddress ?? 0;
            if (address == 0) return;

            var suppressedSet = _target?.SuppressedKeyboardUsages.ToHashSet() ?? [];
            currentUsages.IntersectWith(suppressedSet);

            foreach (byte prev in _activeKeyboardUsages)
            {
                if (!currentUsages.Contains(prev))
                {
                    var btn = HidKeyboardUsageMap.MapKeyboardUsage(prev);
                    if (btn != RemoteButton.None) transitions.Add((btn, false));
                }
            }
            foreach (byte cur in currentUsages)
            {
                if (!_activeKeyboardUsages.Contains(cur))
                {
                    var btn = HidKeyboardUsageMap.MapKeyboardUsage(cur);
                    if (btn != RemoteButton.None) transitions.Add((btn, true));
                }
            }

            _activeKeyboardUsages.Clear();
            foreach (byte cur in currentUsages) _activeKeyboardUsages.Add(cur);
        }

        foreach (var (btn, isDown) in transitions)
        {
            AppLogger.Info($"WUDFHost keyboard event: {btn} {(isDown ? "Down" : "Up")} (raw={rawHex}, addr=0x{address:X12})", "WudfHidTapReceiver");
            KeyboardButtonEvent?.Invoke(address, btn, isDown, true);
        }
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
        ulong rawAddress = ActiveBluetoothAddress;
        if (rawAddress != 0)
        {
            RawEventReceived?.Invoke(new WudfTapRawEvent(rawAddress, "consumer_report", rawHex, report.Length, intercepted));
        }
        ulong address;
        var transitions = new List<(RemoteButton Button, bool IsDown)>();
        lock (_lock)
        {
            address = _target?.BluetoothAddress ?? 0;
            if (address == 0) return;

            if (_activeConsumerUsage != 0 && _activeConsumerUsage != usage)
            {
                var prevBtn = HidKeyboardUsageMap.MapConsumerUsage(_activeConsumerUsage);
                if (prevBtn != RemoteButton.None) transitions.Add((prevBtn, false));
                _activeConsumerUsage = 0;
            }
            if (usage != 0 && _activeConsumerUsage != usage)
            {
                var curBtn = HidKeyboardUsageMap.MapConsumerUsage(usage);
                if (curBtn != RemoteButton.None)
                {
                    _activeConsumerUsage = usage;
                    transitions.Add((curBtn, true));
                }
            }
        }

        foreach (var (btn, isDown) in transitions)
        {
            AppLogger.Info($"WUDFHost consumer event: {btn} {(isDown ? "Down" : "Up")} (usage=0x{usage:X4}, intercepted={intercepted}, raw={rawHex}, addr=0x{address:X12})", "WudfHidTapReceiver");
            ConsumerButtonEvent?.Invoke(address, btn, isDown, intercepted);
        }
    }

    private void HandleHogpReport(JsonElement root)
    {
        if (!TryGetString(root, "raw", out string? rawHex) || rawHex.Length == 0 || rawHex.Length % 2 != 0)
            return;

        byte[] report;
        try { report = Convert.FromHexString(rawHex); }
        catch (FormatException) { return; }

        ulong address = ActiveBluetoothAddress;
        if (address == 0) return;

        bool intercepted = TryGetBoolean(root, "intercepted", out bool ic) && ic;
        AppLogger.Info($"WUDFHost HOGP report: len={report.Length}, intercepted={intercepted}, raw={rawHex}, addr=0x{address:X12}", "WudfHidTapReceiver");
        RawEventReceived?.Invoke(new WudfTapRawEvent(address, "hogp_report", rawHex, report.Length, intercepted));
        HogpReportReceived?.Invoke(address, report);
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
