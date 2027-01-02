// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Runtime.InteropServices;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;
using RemoteBuddy.Core.Remotes.GoogleTVG10;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.ViewModels;

public partial class MainViewModel
{
    // One Gadget runs per WUDFHost.exe PID, so receivers are shared by all devices hosted by that PID.
    private readonly Dictionary<int, WudfHidTapReceiver> _wudfTapReceivers = [];
    private readonly Dictionary<int, Action<WudfTapStatus, string>> _wudfStatusHandlers = [];
    private readonly Dictionary<(ulong Address, byte ReportGroup), HashSet<RemoteButton>> _wudfHogpHeldButtons = [];
    private readonly HashSet<ulong> _wudfHogpVoiceSearchHeld = [];
    private readonly Dictionary<ulong, int> _wudfReceiverHostPids = [];
    private readonly Dictionary<int, (ulong Address, Guid? ContainerId)> _wudfExclusiveHostTargets = [];
    private readonly HashSet<int> _wudfArmedHostPids = [];
    private readonly HashSet<ulong> _wudfUnavailableLogged = [];
    private readonly HashSet<ulong> _wudfAutoRecoveryInFlight = [];
    private readonly HashSet<int> _wudfRelocationChecksInFlight = [];
    private readonly object _wudfAutoRecoveryLock = new();
    private readonly Dictionary<int, Task> _wudfHostOpChains = [];
    private readonly object _wudfHostOpLock = new();
    private readonly object _wudfHogpLayoutLock = new();
    private (bool Resolved, bool FileExists, long FileLength, DateTime LastWriteTimeUtc, bool Matched, HidOverGattLayout? Layout, string Sha256) _cachedHogpLayoutResult;
    private long _wudfSyncGeneration;
    private string? _loggedHidOverGattSha256;

    internal Func<ulong, WudfHidTapReceiver?>? WudfTapReceiverOverrideForTest { get; set; }
    internal Func<int, bool>? IsWudfHostProcessAliveForTest { get; set; }
    internal Func<ulong, Guid?, (bool Found, int HostPid)>? TryFindWudfHostPidForTest { get; set; }
    internal int WudfRelocationPollDelayMs { get; set; } = 500;
    internal int WudfRelocationMaxAttempts { get; set; } = 10;

    private bool IsWudfTapActive(ulong address)
    {
        var receiver = WudfTapReceiverOverrideForTest?.Invoke(address);
        if (receiver is null && _wudfReceiverHostPids.TryGetValue(address, out int pid))
            _wudfTapReceivers.TryGetValue(pid, out receiver);
        return receiver is { IsActive: true } && receiver.HasTarget(address);
    }

    private static bool IsWudfTapSupportedHost()
    {
        if (!OperatingSystem.IsWindows() || !FridaGadgetAssets.IsSupportedArchitecture(RuntimeInformation.ProcessArchitecture))
            return false;

        string procName = Process.GetCurrentProcess().ProcessName;
        return !procName.Contains("testhost", StringComparison.OrdinalIgnoreCase) &&
               !procName.Contains("vstest", StringComparison.OrdinalIgnoreCase) &&
               !procName.Contains("xunit", StringComparison.OrdinalIgnoreCase);
    }

    private readonly record struct WudfSyncDeviceSnapshot(
        ulong BluetoothAddress,
        string DisplayName,
        Guid? ContainerId,
        HidHookNonManagedSpec? NonManaged);

    private readonly record struct WudfSyncScanResult(
        bool HogpMatched,
        HidOverGattLayout? HogpLayout,
        string DllSha256,
        List<(WudfSyncDeviceSnapshot Device, int? HostPid, string Reason)> UnavailableTargets,
        List<(ulong Address, Guid? ContainerId)> MissingHostTargets,
        Dictionary<int, List<WudfTapTargetConfig>> HostGroups);

    private (bool Matched, HidOverGattLayout? Layout, string Sha256) ResolveCachedHidOverGattLayout()
    {
        bool fileExists = false;
        long fileLength = 0;
        DateTime lastWriteTimeUtc = DateTime.MinValue;
        try
        {
            var fileInfo = new System.IO.FileInfo(HidOverGattLayouts.DefaultModulePath);
            fileExists = fileInfo.Exists;
            if (fileExists)
            {
                fileLength = fileInfo.Length;
                lastWriteTimeUtc = fileInfo.LastWriteTimeUtc;
            }
        }
        catch
        {
            // Fall through to fresh resolution if file metadata cannot be inspected.
        }

        lock (_wudfHogpLayoutLock)
        {
            if (_cachedHogpLayoutResult.Resolved &&
                _cachedHogpLayoutResult.FileExists == fileExists &&
                _cachedHogpLayoutResult.FileLength == fileLength &&
                _cachedHogpLayoutResult.LastWriteTimeUtc == lastWriteTimeUtc)
            {
                return (_cachedHogpLayoutResult.Matched, _cachedHogpLayoutResult.Layout, _cachedHogpLayoutResult.Sha256);
            }
        }

        bool matched = HidOverGattLayouts.TryResolveFromFile(HidOverGattLayouts.DefaultModulePath, out var resolvedLayout, out string dllSha256);
        lock (_wudfHogpLayoutLock)
        {
            _cachedHogpLayoutResult = (true, fileExists, fileLength, lastWriteTimeUtc, matched, matched ? resolvedLayout : null, dllSha256);
        }
        return (matched, matched ? resolvedLayout : null, dllSha256);
    }

    private Task EnqueueWudfHostOperation(int pid, Action operation)
    {
        lock (_wudfHostOpLock)
        {
            Task previous = _wudfHostOpChains.TryGetValue(pid, out var existing) ? existing : Task.CompletedTask;
            Task next = null!;
            next = previous.ContinueWith(
                _ =>
                {
                    try { operation(); }
                    catch (Exception ex) { AppLogger.Warn($"WUDFHost background operation failed for PID {pid}: {ex.Message}", "MainViewModel"); }
                    finally
                    {
                        lock (_wudfHostOpLock)
                        {
                            if (_wudfHostOpChains.TryGetValue(pid, out var current) && ReferenceEquals(current, next))
                            {
                                _wudfHostOpChains.Remove(pid);
                            }
                        }
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default);
            _wudfHostOpChains[pid] = next;
            return next;
        }
    }

    private void SyncWudfTapReceivers(IReadOnlyList<RemoteDevice> ready)
    {
        var readyAddresses = ready.Select(d => d.BluetoothAddress).ToHashSet();
        var deviceNames = ready.ToDictionary(d => d.BluetoothAddress, d => d.DisplayName);
        foreach (ulong stale in _wudfReceiverHostPids.Keys.Where(addr => !readyAddresses.Contains(addr)).ToArray())
        {
            DisposeWudfTapReceiver(stale);
        }
        foreach (var staleUi in EnvironmentVm.WudfDevices.Where(d => !readyAddresses.Contains(d.BluetoothAddress)).ToArray())
        {
            EnvironmentVm.RemoveWudfTapDeviceState(staleUi.BluetoothAddress);
        }

        if (!IsWudfTapSupportedHost())
            return;

        if (ready.Count == 0)
        {
            _wudfSyncGeneration++;
            foreach (int stalePid in _wudfTapReceivers.Keys.ToArray())
            {
                DisposeWudfTapHost(stalePid);
            }
            return;
        }

        EnvironmentVm.RefreshWudfTapAssetStatus();

        if (!IsAdministratorForTest() || FridaGadgetAssets.FindBundledDllPath() == null)
            return;

        long syncGen = ++_wudfSyncGeneration;
        var snapshots = ready
            .Select(device =>
            {
                var (_, definition) = ResolveEffectiveRemote(device);
                return new WudfSyncDeviceSnapshot(
                    device.BluetoothAddress,
                    device.DisplayName,
                    _bluetoothManager.GetDeviceContainerId(device.BluetoothAddress) ?? device.ContainerId,
                    definition.HookNonManaged);
            })
            .ToArray();

        _ = Task.Run(() =>
        {
            try
            {
                var (hogpMatched, cachedHogpLayout, dllSha256) = ResolveCachedHidOverGattLayout();
                var hostGroups = new Dictionary<int, List<WudfTapTargetConfig>>();
                var unavailableTargets = new List<(WudfSyncDeviceSnapshot Device, int? HostPid, string Reason)>();
                var missingHostTargets = new List<(ulong Address, Guid? ContainerId)>();

                foreach (var device in snapshots)
                {
                    ulong address = device.BluetoothAddress;
                    if (!WudfHostLocator.TryFindHost(address, device.ContainerId, out var hostTarget, out string locateReason))
                    {
                        unavailableTargets.Add((device, null, locateReason));
                        if (locateReason == "no_matching_host")
                            missingHostTargets.Add((address, device.ContainerId));
                        continue;
                    }

                    if (string.IsNullOrEmpty(hostTarget.SourceKey))
                    {
                        unavailableTargets.Add((device, hostTarget.HostPid, "missing_source_key"));
                        continue;
                    }

                    bool exclusive = WudfHostLocator.IsHostExclusiveForDevice(hostTarget.HostPid, hostTarget.ContainerId);
                    var config = new WudfTapTargetConfig(
                        address,
                        hostTarget.SourceKey,
                        exclusive,
                        cachedHogpLayout,
                        NonManaged: device.NonManaged);

                    if (!hostGroups.TryGetValue(hostTarget.HostPid, out var group))
                    {
                        group = [];
                        hostGroups[hostTarget.HostPid] = group;
                    }
                    group.Add(config);
                }

                var scanResult = new WudfSyncScanResult(
                    hogpMatched,
                    cachedHogpLayout,
                    dllSha256,
                    unavailableTargets,
                    missingHostTargets,
                    hostGroups);

                RunOnUi(() => ApplyWudfTapSyncResult(syncGen, deviceNames, scanResult));
            }
            catch (Exception ex)
            {
                if (!_disposed)
                    AppLogger.Warn($"Background WUDFHost tap sync failed: {ex.Message}", "MainViewModel");
            }
        });
    }

    private void ApplyWudfTapSyncResult(
        long syncGen,
        Dictionary<ulong, string> deviceNames,
        WudfSyncScanResult scanResult)
    {
        if (_disposed || _isNewRemoteProbeActive || syncGen != _wudfSyncGeneration)
            return;

        EnvironmentVm.UpdateWudfHidOverGattInfo(scanResult.HogpMatched, scanResult.DllSha256, scanResult.HogpLayout);
        if (scanResult.HogpMatched && scanResult.HogpLayout is { } resolvedLayout)
        {
            if (!string.Equals(_loggedHidOverGattSha256, scanResult.DllSha256, StringComparison.OrdinalIgnoreCase))
            {
                _loggedHidOverGattSha256 = scanResult.DllSha256;
                AppLogger.Info($"Matched built-in hidovergatt.dll layout: sha256={scanResult.DllSha256}, build={resolvedLayout.BuildVersion ?? "unknown"}, rva=0x{resolvedLayout.OnReportValueChangedRva:X}, addrOffset={resolvedLayout.AddressOffset}", "MainViewModel");
            }
        }
        else if (!string.IsNullOrEmpty(scanResult.DllSha256) && !string.Equals(_loggedHidOverGattSha256, scanResult.DllSha256, StringComparison.OrdinalIgnoreCase))
        {
            _loggedHidOverGattSha256 = scanResult.DllSha256;
            AppLogger.Info($"hidovergatt.dll sha256={scanResult.DllSha256} is not in built-in layout table (no PDB download); UMDF_COPY_IOCTL remains available", "MainViewModel");
        }

        foreach (var (device, hostPid, reason) in scanResult.UnavailableTargets)
        {
            if (!_bluetoothManager.IsDeviceReady(device.BluetoothAddress))
                continue;
            EnvironmentVm.ReportWudfTapDeviceState(device.BluetoothAddress, device.DisplayName, hostPid, WudfTapStatus.Unavailable, reason);
            if (hostPid == null && _wudfUnavailableLogged.Add(device.BluetoothAddress))
            {
                AppLogger.Info($"WUDFHost tap unavailable for addr=0x{device.BluetoothAddress:X12}: reason={reason}; falling back to RawInput/HID", "MainViewModel");
            }
        }

        foreach (var group in scanResult.HostGroups.Values)
        {
            foreach (var config in group)
            {
                WudfHostRecovery.ResetAutoRecoveryState(config.BluetoothAddress);
            }
        }

        foreach (int stalePid in _wudfTapReceivers.Keys.Where(pid => !scanResult.HostGroups.ContainsKey(pid)).ToArray())
        {
            DisposeWudfTapHost(stalePid);
        }

        var cachedHogpLayout = scanResult.HogpLayout;
        foreach (var (pid, configs) in scanResult.HostGroups)
        {
            var readyConfigs = configs.Where(c => _bluetoothManager.IsDeviceReady(c.BluetoothAddress)).ToList();
            if (readyConfigs.Count == 0)
            {
                DisposeWudfTapHost(pid);
                continue;
            }

            if (_wudfTapReceivers.TryGetValue(pid, out var existing))
            {
                if (existing.Status is WudfTapStatus.Failed or WudfTapStatus.Idle)
                {
                    DisposeWudfTapHost(pid);
                }
                else
                {
                    foreach (var config in readyConfigs)
                    {
                        bool newlyAdded = !_wudfReceiverHostPids.ContainsKey(config.BluetoothAddress);
                        _wudfReceiverHostPids[config.BluetoothAddress] = pid;
                        if (newlyAdded)
                        {
                            if (existing.IsActive)
                            {
                                CancelActivePressesForSources(config.BluetoothAddress, InputSource.RawInput, InputSource.HidReader);
                            }
                            EnvironmentVm.ReportWudfTapDeviceState(
                                config.BluetoothAddress,
                                deviceNames.GetValueOrDefault(config.BluetoothAddress, $"0x{config.BluetoothAddress:X12}"),
                                pid,
                                existing.Status,
                                existing.LastReason,
                                sourceEntryStatus: existing.SourceEntryStatus);
                        }
                    }
                    existing.UpdateTargets(readyConfigs);
                    UpdateExclusiveHostTargetTracking(pid, readyConfigs);
                    continue;
                }
            }

            var receiver = new WudfHidTapReceiver();
            // Mark starting with the initial complete target set before the injection task
            // is scheduled so concurrent target syncs (add/remove/clear) stay authoritative.
            receiver.MarkStartPending(readyConfigs);
            receiver.DefinitionResolver = address =>
                KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == address) is { } resolvedDevice
                    ? ResolveEffectiveRemote(resolvedDevice).Definition
                    : null;
            receiver.KeyboardButtonEvent += OnWudfKeyboardButton;
            receiver.ConsumerButtonEvent += OnWudfConsumerButton;
            receiver.ForcedButtonReleaseRequested += OnWudfForcedButtonRelease;
            receiver.HogpReportReceived += OnWudfHogpReport;
            receiver.HogpReleaseAllRequested += OnWudfHogpReleaseAll;
            Action<WudfTapStatus, string> statusHandler = (status, reason) => OnWudfTapStatusChanged(receiver, pid, status, reason);
            receiver.StatusChanged += statusHandler;

            _wudfTapReceivers[pid] = receiver;
            _wudfStatusHandlers[pid] = statusHandler;
            UpdateExclusiveHostTargetTracking(pid, readyConfigs);
            foreach (var config in readyConfigs)
            {
                _wudfReceiverHostPids[config.BluetoothAddress] = pid;
                EnvironmentVm.ReportWudfTapDeviceState(
                    config.BluetoothAddress,
                    deviceNames.GetValueOrDefault(config.BluetoothAddress, $"0x{config.BluetoothAddress:X12}"),
                    pid,
                    WudfTapStatus.Starting,
                    "injecting");
            }

            var targetConfigs = readyConfigs.ToArray();
            _ = EnqueueWudfHostOperation(pid, () =>
            {
                var result = receiver.StartAndInject(pid, targetConfigs);
                if (result.Succeeded || string.Equals(result.Reason, "remote_load_timeout", StringComparison.Ordinal))
                {
                    lock (_wudfArmedHostPids) _wudfArmedHostPids.Add(pid);
                }
                var activeTargets = receiver.ActiveTargets;
                var reportedTargets = activeTargets.Count > 0 ? activeTargets : targetConfigs;
                string addresses = string.Join(",", reportedTargets.Select(c => $"0x{c.BluetoothAddress:X12}"));
                AppLogger.Info($"WUDFHost tap start result: hostPid={pid}, addrs={addresses}, kind={result.Kind}, reason={result.Reason}, win32Error={result.Win32Error}, exclusive={reportedTargets.Count(c => c.ExclusiveSourceVerified)}, hogpLayout={cachedHogpLayout.HasValue}", "MainViewModel");
                if (!result.Succeeded)
                {
                    RunOnUi(() =>
                    {
                        if (!_wudfTapReceivers.TryGetValue(pid, out var current) || !ReferenceEquals(current, receiver))
                        {
                            return;
                        }

                        var failStatus = result.Kind == WudfInjectResultKind.Skipped ? WudfTapStatus.Unavailable : WudfTapStatus.Failed;
                        var failAddresses = _wudfReceiverHostPids
                            .Where(pair => pair.Value == pid)
                            .Select(pair => pair.Key)
                            .ToArray();
                        foreach (ulong address in failAddresses)
                        {
                            string deviceName = deviceNames.GetValueOrDefault(
                                address,
                                KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == address)?.DisplayName ?? $"0x{address:X12}");
                            EnvironmentVm.ReportWudfTapDeviceState(
                                address,
                                deviceName,
                                pid,
                                failStatus,
                                result.Reason,
                                sourceEntryStatus: receiver.SourceEntryStatus,
                                win32Error: result.Win32Error,
                                actualHash: result.ActualHash,
                                loadedModulePath: result.LoadedModulePath);
                        }
                        bool hasExclusive = _wudfExclusiveHostTargets.TryGetValue(pid, out var exclusiveTarget);
                        DisposeWudfTapHost(pid);
                        if (string.Equals(result.Reason, "stale_gadget_loaded", StringComparison.Ordinal))
                        {
                            if (hasExclusive)
                            {
                                ScheduleExclusiveWudfHostRecovery(exclusiveTarget.Address, exclusiveTarget.ContainerId, pid, result.Reason);
                            }
                            else
                            {
                                AppLogger.Info($"WUDFHost auto-recovery skipped for PID {pid} (reason={result.Reason}): host is shared (exclusive=0)", "MainViewModel");
                            }
                        }
                    });
                }
            });
        }

        ScheduleMissingWudfHostRecovery(scanResult.MissingHostTargets);
    }

    private void ScheduleMissingWudfHostRecovery(IReadOnlyList<(ulong Address, Guid? ContainerId)> missingHostTargets)
    {
        if (missingHostTargets.Count == 0 || !IsAdministratorForTest() ||
            FridaGadgetAssets.FindBundledDllPath() == null)
            return;

        DateTimeOffset now = DateTimeOffset.Now;
        var candidates = new List<(ulong Address, Guid? ContainerId)>();
        lock (_wudfAutoRecoveryLock)
        {
            foreach (var target in missingHostTargets)
            {
                if (_wudfAutoRecoveryInFlight.Contains(target.Address) ||
                    !WudfHostRecovery.CanAttemptAutoRecovery(target.Address, now))
                    continue;
                _wudfAutoRecoveryInFlight.Add(target.Address);
                WudfHostRecovery.RecordAutoRecoveryAttempt(target.Address, now);
                candidates.Add(target);
            }
        }

        if (candidates.Count == 0)
            return;

        var targets = candidates.ToArray();
        AppLogger.Info($"WUDFHost auto-recovery scheduled: addrs={string.Join(",", targets.Select(t => $"0x{t.Address:X12}"))}", "MainViewModel");
        _ = Task.Run(() => RunMissingWudfHostRecoveryAsync(targets));
    }

    private async Task RunMissingWudfHostRecoveryAsync((ulong Address, Guid? ContainerId)[] targets)
    {
        try
        {
            // Give Windows a moment to publish HostPid for a device that is still enumerating.
            await Task.Delay(1500).ConfigureAwait(false);
            var stillMissing = targets.Where(t => !CanLocateWudfHost(t.Address, t.ContainerId)).ToArray();
            if (stillMissing.Length == 0)
            {
                AppLogger.Info("WUDFHost auto-recovery skipped: host bindings appeared before device restart", "MainViewModel");
                return;
            }

            var result = WudfHostRecovery.RestartRemoteHidDevices(stillMissing.Select(t => t.Address));
            AppLogger.Info($"WUDFHost auto-recovery restart: success={result.Success}, restarted={result.RestartedInstanceIds.Count}, error={result.Error ?? "none"}", "MainViewModel");
            if (!result.Success)
                return;

            for (int attempt = 0; attempt < 12; attempt++)
            {
                await Task.Delay(500).ConfigureAwait(false);
                if (stillMissing.Any(t => CanLocateWudfHost(t.Address, t.ContainerId)))
                    break;
            }
        }
        finally
        {
            lock (_wudfAutoRecoveryLock)
            {
                foreach (var target in targets)
                    _wudfAutoRecoveryInFlight.Remove(target.Address);
            }
        }

        RunOnUi(RefreshInputSources);
    }

    private void UpdateExclusiveHostTargetTracking(int pid, IReadOnlyList<WudfTapTargetConfig> configs)
    {
        if (configs.Count == 1 && configs[0].ExclusiveSourceVerified)
        {
            ulong address = configs[0].BluetoothAddress;
            Guid? containerId = _bluetoothManager.GetDeviceContainerId(address) ??
                                KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == address)?.ContainerId;
            _wudfExclusiveHostTargets[pid] = (address, containerId);
        }
        else
        {
            _wudfExclusiveHostTargets.Remove(pid);
        }
    }

    private void ScheduleExclusiveWudfHostRecovery(ulong address, Guid? containerId, int staleHostPid, string reason)
    {
        if (!IsAdministratorForTest() || FridaGadgetAssets.FindBundledDllPath() == null)
            return;

        DateTimeOffset now = DateTimeOffset.Now;
        lock (_wudfAutoRecoveryLock)
        {
            if (_wudfAutoRecoveryInFlight.Contains(address) ||
                !WudfHostRecovery.CanAttemptExclusiveHostRecovery(address, staleHostPid, now))
                return;
            _wudfAutoRecoveryInFlight.Add(address);
            WudfHostRecovery.RecordExclusiveHostRecoveryAttempt(address, staleHostPid, now);
        }

        AppLogger.Info($"WUDFHost exclusive auto-recovery scheduled: addr=0x{address:X12}, stalePid={staleHostPid}, reason={reason}", "MainViewModel");
        _ = Task.Run(() => RunExclusiveWudfHostRecoveryAsync(address, containerId, staleHostPid));
    }

    private async Task RunExclusiveWudfHostRecoveryAsync(ulong address, Guid? containerId, int staleHostPid)
    {
        try
        {
            var result = WudfHostRecovery.RestartRemoteHidDevices([address]);
            AppLogger.Info($"WUDFHost exclusive auto-recovery restart: addr=0x{address:X12}, stalePid={staleHostPid}, success={result.Success}, restarted={result.RestartedInstanceIds.Count}, error={result.Error ?? "none"}", "MainViewModel");
            if (!result.Success)
                return;

            int newPid = 0;
            for (int attempt = 0; attempt < 12; attempt++)
            {
                await Task.Delay(500).ConfigureAwait(false);
                if (WudfHostLocator.TryFindHost(address, containerId, out var relocated, out _) &&
                    relocated.HostPid != staleHostPid)
                {
                    newPid = relocated.HostPid;
                    break;
                }
            }
            AppLogger.Info($"WUDFHost exclusive auto-recovery host check: addr=0x{address:X12}, stalePid={staleHostPid}, newPid={(newPid > 0 ? newPid.ToString() : "unchanged_or_missing")}", "MainViewModel");
        }
        finally
        {
            lock (_wudfAutoRecoveryLock)
            {
                _wudfAutoRecoveryInFlight.Remove(address);
            }
        }

        if (!_disposed)
            RunOnUi(RefreshInputSources);
    }

    private static bool CanLocateWudfHost(ulong address, Guid? containerId) =>
        WudfHostLocator.TryFindHost(address, containerId, out _, out _);

    private void SyncWudfTapForReadyRemotes()
    {
        if (_disposed || _isNewRemoteProbeActive)
            return;

        var ready = KnownRemotes()
            .DistinctBy(device => device.BluetoothAddress)
            .Where(device => _bluetoothManager.IsDeviceReady(device.BluetoothAddress))
            .ToArray();
        SyncWudfTapReceivers(ready);
    }

    private (bool Found, int HostPid) TryFindTargetHostPid(ulong address, Guid? containerId)
    {
        if (TryFindWudfHostPidForTest is { } overrideLookup)
            return overrideLookup(address, containerId);

        return WudfHostLocator.TryFindHost(address, containerId, out var target, out _)
            ? (true, target.HostPid)
            : (false, 0);
    }

    private bool IsHostAlive(int pid) =>
        IsWudfHostProcessAliveForTest?.Invoke(pid) ?? WudfHostInjector.IsHostProcessAlive(pid);

    private void ScheduleWudfHostRelocationCheck(
        int staleHostPid,
        (ulong Address, Guid? ContainerId)[] affectedTargets,
        (ulong Address, Guid? ContainerId)? exclusiveTarget,
        string reason,
        bool isTimeout)
    {
        if (_disposed || affectedTargets.Length == 0 || !IsAdministratorForTest())
            return;
        if (TryFindWudfHostPidForTest == null && FridaGadgetAssets.FindBundledDllPath() == null)
            return;

        _ = Task.Run(() => RunWudfHostRelocationCheckAsync(staleHostPid, affectedTargets, exclusiveTarget, reason, isTimeout));
    }

    internal async Task<bool> RunWudfHostRelocationCheckAsync(
        int staleHostPid,
        (ulong Address, Guid? ContainerId)[] affectedTargets,
        (ulong Address, Guid? ContainerId)? exclusiveTarget,
        string reason,
        bool isTimeout)
    {
        if (_disposed || staleHostPid <= 0 || affectedTargets.Length == 0)
            return false;

        lock (_wudfAutoRecoveryLock)
        {
            if (!_wudfRelocationChecksInFlight.Add(staleHostPid))
                return false;
        }

        try
        {
            foreach (var (address, containerId) in affectedTargets)
            {
                var (found, newPid) = TryFindTargetHostPid(address, containerId);
                if (found && newPid > 0 && newPid != staleHostPid)
                {
                    AppLogger.Info($"WUDFHost host PID relocated after {reason}: oldPid={staleHostPid}, newPid={newPid}; re-syncing WUDFHost tap", "MainViewModel");
                    if (!_disposed) RunOnUi(SyncWudfTapForReadyRemotes);
                    return true;
                }
            }

            bool oldPidAlive = IsHostAlive(staleHostPid);
            if (!oldPidAlive)
            {
                AppLogger.Info($"WUDFHost PID {staleHostPid} exited after {reason}; waiting for UMDF replacement host", "MainViewModel");
                for (int attempt = 0; attempt < WudfRelocationMaxAttempts; attempt++)
                {
                    await Task.Delay(WudfRelocationPollDelayMs).ConfigureAwait(false);
                    if (_disposed) return false;

                    foreach (var (address, containerId) in affectedTargets)
                    {
                        var (found, newPid) = TryFindTargetHostPid(address, containerId);
                        if (found && newPid > 0 && newPid != staleHostPid)
                        {
                            AppLogger.Info($"WUDFHost replacement host detected after {reason}: oldPid={staleHostPid}, newPid={newPid}; re-syncing WUDFHost tap", "MainViewModel");
                            if (!_disposed) RunOnUi(SyncWudfTapForReadyRemotes);
                            return true;
                        }
                    }
                }

                AppLogger.Info($"WUDFHost PID {staleHostPid} exited after {reason} and no replacement host appeared yet; refreshing input sources", "MainViewModel");
                if (!_disposed) RunOnUi(SyncWudfTapForReadyRemotes);
                return true;
            }

            if (isTimeout)
            {
                if (exclusiveTarget is { } exclusive)
                {
                    RunOnUi(() =>
                    {
                        if (!_disposed)
                            ScheduleExclusiveWudfHostRecovery(exclusive.Address, exclusive.ContainerId, staleHostPid, reason);
                    });
                }
                else
                {
                    AppLogger.Info($"WUDFHost auto-recovery skipped for PID {staleHostPid} (reason={reason}): host is shared (exclusive=0), oldPidAlive=True", "MainViewModel");
                }
            }
            else
            {
                AppLogger.Info($"WUDFHost client disconnected while PID {staleHostPid} is still alive (unchanged); waiting for Gadget reconnect", "MainViewModel");
            }

            return false;
        }
        finally
        {
            lock (_wudfAutoRecoveryLock)
            {
                _wudfRelocationChecksInFlight.Remove(staleHostPid);
            }
        }
    }

    private void OnWudfTapStatusChanged(WudfHidTapReceiver receiver, int hostPid, WudfTapStatus status, string reason) => RunOnUi(() =>
    {
        AppLogger.Info($"WUDFHost tap status changed: hostPid={hostPid}, status={status}, reason={reason}, sourceEntryStatus={receiver.SourceEntryStatus}", "MainViewModel");
        if (_wudfTapReceivers.TryGetValue(hostPid, out var current) &&
            ReferenceEquals(current, receiver) &&
            !(status == WudfTapStatus.Idle && reason == "stopped"))
        {
            foreach (ulong address in _wudfReceiverHostPids.Where(pair => pair.Value == hostPid).Select(pair => pair.Key).ToArray())
            {
                if (status == WudfTapStatus.Connected && receiver.IsActive && receiver.HasTarget(address))
                {
                    WudfHostRecovery.ResetExclusiveHostRecoveryState(address);
                    CancelActivePressesForSources(address, InputSource.RawInput, InputSource.HidReader);
                }
                string deviceName = KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == address)?.DisplayName ?? $"0x{address:X12}";
                EnvironmentVm.ReportWudfTapDeviceState(
                    address,
                    deviceName,
                    hostPid,
                    status,
                    reason,
                    sourceEntryStatus: receiver.SourceEntryStatus);
            }

            bool isTimeout = status == WudfTapStatus.Failed && string.Equals(reason, "gadget_connect_timeout", StringComparison.Ordinal);
            bool isDisconnect = status == WudfTapStatus.Disconnected && string.Equals(reason, "client_disconnected", StringComparison.Ordinal);
            if (isTimeout || isDisconnect)
            {
                var knownByAddress = KnownRemotes()
                    .DistinctBy(d => d.BluetoothAddress)
                    .ToDictionary(d => d.BluetoothAddress);
                var affectedTargets = _wudfReceiverHostPids
                    .Where(pair => pair.Value == hostPid && _bluetoothManager.IsDeviceReady(pair.Key))
                    .Select(pair => (
                        Address: pair.Key,
                        ContainerId: _bluetoothManager.GetDeviceContainerId(pair.Key) ??
                                     knownByAddress.GetValueOrDefault(pair.Key)?.ContainerId))
                    .ToArray();
                (ulong Address, Guid? ContainerId)? exclusiveTarget = _wudfExclusiveHostTargets.TryGetValue(hostPid, out var excl)
                    ? excl
                    : null;
                ScheduleWudfHostRelocationCheck(hostPid, affectedTargets, exclusiveTarget, reason, isTimeout);
            }
        }
    });

    private void OnWudfKeyboardButton(ulong address, RemoteButton button, bool isDown, bool intercepted)
    {
        if (!intercepted) return;
        RunOnUi(() => HandleDeviceButton(address, button, isDown, InputSource.WudfTap));
    }

    private void OnWudfConsumerButton(ulong address, RemoteButton button, bool isDown, bool intercepted)
    {
        if (!intercepted) return;
        RunOnUi(() => HandleDeviceButton(address, button, isDown, InputSource.WudfTap));
    }

    internal void OnWudfForcedButtonRelease(ulong address, RemoteButton button, bool isKeyboard, string reason)
    {
        RunOnUi(() => CancelButtonPressForSource(address, button, InputSource.WudfTap));
    }

    internal static byte ResolveHogpReportGroup(RemoteModelType model, byte[] report)
    {
        if (report.Length == 0) return 0;
        return model switch
        {
            RemoteModelType.GoogleTVG10 =>
                GoogleTVG10Definition.IsReport2VolumeQuirk(report, out _) ? (byte)2
                : report.Length is 2 or 3 || (report.Length == 4 && report[0] == 1) ? (byte)1
                : (byte)0,
            RemoteModelType.G10SProBT or RemoteModelType.T1Remote =>
                (report.Length == 9 && report[0] == 1) || report.Length == 8 ? (byte)1
                : (report.Length is 3 or 5 && report[0] == 2) || (report.Length == 2 && report[0] != 3) ? (byte)2
                : (report.Length == 2 && report[0] == 3) || report.Length == 1 ? (byte)3
                : (byte)0,
            RemoteModelType.XiaomiRC001 or RemoteModelType.XiaomiRC003 =>
                (report.Length == 9 && report[0] == 1) || report.Length == 8 ? (byte)1
                : report.Length is 2 or 3 ? (byte)2
                : (byte)0,
            RemoteModelType.GoogleZTKAIR57 =>
                report.Length is 6 or 7 ? (byte)1
                : report.Length is 2 or 3 ? (byte)2
                : (byte)0,
            _ => 0
        };
    }

    internal void OnWudfHogpReport(ulong address, byte[] report)
    {
        RunOnUi(() =>
        {
            // A queued report can outlive its device, especially when another remote
            // keeps the shared host alive. Never recreate held state for a lost peer.
            if (_disposed || _isNewRemoteProbeActive || !_bluetoothManager.IsDeviceReady(address)) return;
            var device = KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == address);
            if (device == null) return;

            var (_, definition) = ResolveEffectiveRemote(device);
            byte reportGroup = ResolveHogpReportGroup(definition.ModelType, report);
            var groupKey = (address, reportGroup);
            if (definition.IsSpecialVoiceSearchHidReport(report))
            {
                // Voice search replaces the previous Consumer usage even without a zero report.
                if (_wudfHogpHeldButtons.Remove(groupKey, out var previous))
                {
                    foreach (var btn in previous)
                        HandleDeviceButton(address, btn, false, InputSource.WudfTap);
                }
                if (_wudfHogpVoiceSearchHeld.Add(address))
                {
                    _bluetoothManager.NotifyHidVoiceSearchFallback(address, isDown: true, HidVoiceSearchSource.WudfTap);
                }
                return;
            }

            if (reportGroup == 2 && _wudfHogpVoiceSearchHeld.Remove(address))
            {
                _bluetoothManager.NotifyHidVoiceSearchFallback(address, isDown: false, HidVoiceSearchSource.WudfTap);
            }

            var decoded = definition.DecodeHidReport(report);
            if (!decoded.Recognized) return;

            if (!_wudfHogpHeldButtons.TryGetValue(groupKey, out var held))
            {
                held = [];
                _wudfHogpHeldButtons[groupKey] = held;
            }

            var current = new HashSet<RemoteButton>(decoded.Buttons);
            if (decoded.VoiceHoldPressed)
            {
                current.Add(RemoteButton.Voice);
            }
            foreach (var btn in held.Except(current).ToArray())
            {
                held.Remove(btn);
                HandleDeviceButton(address, btn, false, InputSource.WudfTap);
            }
            foreach (var btn in current)
            {
                if (held.Add(btn))
                {
                    HandleDeviceButton(address, btn, true, InputSource.WudfTap);
                }
            }
        });
    }

    internal void OnWudfHogpReleaseAll(ulong address)
    {
        RunOnUi(() => ReleaseWudfHogpHeldButtons(address));
    }

    private void ReleaseWudfHogpHeldButtons(ulong address)
    {
        if (_wudfHogpVoiceSearchHeld.Remove(address))
        {
            _bluetoothManager.NotifyHidVoiceSearchFallback(address, isDown: false, HidVoiceSearchSource.WudfTap);
        }

        var keys = _wudfHogpHeldButtons.Keys.Where(k => k.Address == address).ToArray();
        if (keys.Length == 0)
            return;

        foreach (var key in keys)
        {
            if (!_wudfHogpHeldButtons.Remove(key, out var held) || held.Count == 0)
                continue;

            foreach (var btn in held)
            {
                CancelButtonPressForSource(address, btn, InputSource.WudfTap);
            }
        }
    }

    private void DisposeWudfTapReceiver(ulong address)
    {
        if (_wudfReceiverHostPids.Remove(address, out int pid) &&
            _wudfTapReceivers.TryGetValue(pid, out var receiver))
        {
            if (_wudfReceiverHostPids.Any(pair => pair.Value == pid))
                receiver.RemoveTarget(address);
            else
                DisposeWudfTapHost(pid);
        }
        ReleaseWudfHogpHeldButtons(address);
        StopDirectPassthroughForDevice(address);
        _wudfUnavailableLogged.Remove(address);
        WudfHostRecovery.ResetAutoRecoveryState(address);
        ClearObservedButtonSources(address, InputSource.WudfTap);
    }

    private void DisposeWudfTapHost(int pid)
    {
        _wudfExclusiveHostTargets.Remove(pid);
        if (_wudfTapReceivers.Remove(pid, out var receiver))
        {
            receiver.KeyboardButtonEvent -= OnWudfKeyboardButton;
            receiver.ConsumerButtonEvent -= OnWudfConsumerButton;
            receiver.ForcedButtonReleaseRequested -= OnWudfForcedButtonRelease;
            receiver.HogpReportReceived -= OnWudfHogpReport;
            receiver.HogpReleaseAllRequested -= OnWudfHogpReleaseAll;
            if (_wudfStatusHandlers.Remove(pid, out var statusHandler))
                receiver.StatusChanged -= statusHandler;

            void Teardown()
            {
                receiver.Dispose();
                bool shouldDisarm;
                lock (_wudfArmedHostPids) shouldDisarm = _wudfArmedHostPids.Remove(pid);
                if (shouldDisarm && IsWudfTapSupportedHost())
                    WudfHostInjector.TryDisarmRuntimeConfig(pid);
            }

            if (_disposed)
            {
                Teardown();
            }
            else
            {
                _ = EnqueueWudfHostOperation(pid, Teardown);
            }
        }
        foreach (ulong address in _wudfReceiverHostPids.Where(pair => pair.Value == pid).Select(pair => pair.Key).ToArray())
        {
            _wudfReceiverHostPids.Remove(address);
            ReleaseWudfHogpHeldButtons(address);
            StopDirectPassthroughForDevice(address);
            _wudfUnavailableLogged.Remove(address);
            ClearObservedButtonSources(address, InputSource.WudfTap);
        }
    }

    private void DisposeWudfTapReceivers()
    {
        foreach (int pid in _wudfTapReceivers.Keys.ToArray())
        {
            DisposeWudfTapHost(pid);
        }
        foreach (ulong address in _wudfHogpHeldButtons.Keys.Select(k => k.Address).Concat(_wudfHogpVoiceSearchHeld).Distinct().ToArray())
            ReleaseWudfHogpHeldButtons(address);
        _wudfReceiverHostPids.Clear();
    }
}
