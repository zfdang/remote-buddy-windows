// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Runtime.InteropServices;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.ViewModels;

public partial class MainViewModel
{
    // One Gadget runs per WUDFHost.exe PID, so receivers are shared by all devices hosted by that PID.
    private readonly Dictionary<int, WudfHidTapReceiver> _wudfTapReceivers = [];
    private readonly Dictionary<int, Action<WudfTapStatus, string>> _wudfStatusHandlers = [];
    private readonly Dictionary<(ulong Address, byte ReportGroup), HashSet<RemoteButton>> _wudfHogpHeldButtons = [];
    private readonly Dictionary<ulong, int> _wudfReceiverHostPids = [];
    private readonly HashSet<int> _wudfArmedHostPids = [];
    private readonly HashSet<ulong> _wudfUnavailableLogged = [];
    private readonly HashSet<ulong> _wudfAutoRecoveryInFlight = [];
    private readonly object _wudfAutoRecoveryLock = new();
    private string? _loggedHidOverGattSha256;

    internal Func<ulong, WudfHidTapReceiver?>? WudfTapReceiverOverrideForTest { get; set; }

    private bool IsWudfTapActive(ulong address) =>
        _wudfReceiverHostPids.TryGetValue(address, out int pid) &&
        _wudfTapReceivers.TryGetValue(pid, out var receiver) &&
        receiver.IsActive && receiver.HasTarget(address);

    private static bool IsWudfTapSupportedHost()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return false;

        string procName = Process.GetCurrentProcess().ProcessName;
        return !procName.Contains("testhost", StringComparison.OrdinalIgnoreCase) &&
               !procName.Contains("vstest", StringComparison.OrdinalIgnoreCase) &&
               !procName.Contains("xunit", StringComparison.OrdinalIgnoreCase);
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

        EnvironmentVm.RefreshWudfTapAssetStatus();

        if (!IsAdministratorForTest() || FridaGadgetAssets.FindBundledDllPath() == null)
            return;

        HidOverGattLayout? cachedHogpLayout = null;
        bool hogpMatched = HidOverGattLayouts.TryResolveFromFile(HidOverGattLayouts.DefaultModulePath, out var resolvedLayout, out string dllSha256);
        EnvironmentVm.UpdateWudfHidOverGattInfo(hogpMatched, dllSha256, hogpMatched ? resolvedLayout : null);
        if (hogpMatched)
        {
            cachedHogpLayout = resolvedLayout;
            if (!string.Equals(_loggedHidOverGattSha256, dllSha256, StringComparison.OrdinalIgnoreCase))
            {
                _loggedHidOverGattSha256 = dllSha256;
                AppLogger.Info($"Matched built-in hidovergatt.dll layout: sha256={dllSha256}, build={resolvedLayout.BuildVersion ?? "unknown"}, rva=0x{resolvedLayout.OnReportValueChangedRva:X}, addrOffset={resolvedLayout.AddressOffset}", "MainViewModel");
            }
        }
        else if (!string.IsNullOrEmpty(dllSha256) && !string.Equals(_loggedHidOverGattSha256, dllSha256, StringComparison.OrdinalIgnoreCase))
        {
            _loggedHidOverGattSha256 = dllSha256;
            AppLogger.Info($"hidovergatt.dll sha256={dllSha256} is not in built-in layout table (no PDB download); UMDF_COPY_IOCTL remains available", "MainViewModel");
        }

        var hostGroups = new Dictionary<int, List<WudfTapTargetConfig>>();
        var missingHostTargets = new List<(ulong Address, Guid? ContainerId)>();
        foreach (var device in ready)
        {
            ulong address = device.BluetoothAddress;

            if (!WudfHostLocator.TryFindHost(address, device.ContainerId, out var hostTarget, out string locateReason))
            {
                EnvironmentVm.ReportWudfTapDeviceState(address, device.DisplayName, null, WudfTapStatus.Unavailable, locateReason);
                if (_wudfUnavailableLogged.Add(address))
                {
                    AppLogger.Info($"WUDFHost tap unavailable for addr=0x{address:X12}: reason={locateReason}; falling back to RawInput/HID", "MainViewModel");
                }
                if (locateReason == "no_matching_host")
                    missingHostTargets.Add((address, device.ContainerId));
                continue;
            }
            WudfHostRecovery.ResetAutoRecoveryState(address);

            if (string.IsNullOrEmpty(hostTarget.SourceKey))
            {
                EnvironmentVm.ReportWudfTapDeviceState(address, device.DisplayName, hostTarget.HostPid, WudfTapStatus.Unavailable, "missing_source_key");
                continue;
            }

            bool exclusive = WudfHostLocator.IsHostExclusiveForDevice(hostTarget.HostPid, hostTarget.ContainerId);
            var (_, definition) = ResolveEffectiveRemote(device);
            var config = new WudfTapTargetConfig(
                address,
                hostTarget.SourceKey,
                exclusive,
                cachedHogpLayout,
                NonManaged: definition.HookNonManaged);

            if (!hostGroups.TryGetValue(hostTarget.HostPid, out var group))
            {
                group = [];
                hostGroups[hostTarget.HostPid] = group;
            }
            group.Add(config);
        }

        foreach (int stalePid in _wudfTapReceivers.Keys.Where(pid => !hostGroups.ContainsKey(pid)).ToArray())
        {
            DisposeWudfTapHost(stalePid);
        }

        foreach (var (pid, configs) in hostGroups)
        {
            if (_wudfTapReceivers.TryGetValue(pid, out var existing))
            {
                if (existing.Status is WudfTapStatus.Failed or WudfTapStatus.Idle)
                {
                    DisposeWudfTapHost(pid);
                }
                else
                {
                    foreach (var config in configs)
                    {
                        bool newlyAdded = !_wudfReceiverHostPids.ContainsKey(config.BluetoothAddress);
                        _wudfReceiverHostPids[config.BluetoothAddress] = pid;
                        if (newlyAdded)
                        {
                            EnvironmentVm.ReportWudfTapDeviceState(
                                config.BluetoothAddress,
                                deviceNames.GetValueOrDefault(config.BluetoothAddress, $"0x{config.BluetoothAddress:X12}"),
                                pid,
                                existing.Status,
                                existing.LastReason,
                                sourceEntryStatus: existing.SourceEntryStatus);
                        }
                    }
                    existing.UpdateTargets(configs);
                    continue;
                }
            }

            var receiver = new WudfHidTapReceiver();
            // Mark starting before the injection task is scheduled so a concurrent sync
            // updates targets on this receiver instead of disposing and re-injecting it.
            receiver.MarkStartPending();
            receiver.DefinitionResolver = address =>
                KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == address) is { } resolvedDevice
                    ? ResolveEffectiveRemote(resolvedDevice).Definition
                    : null;
            receiver.KeyboardButtonEvent += OnWudfKeyboardButton;
            receiver.ConsumerButtonEvent += OnWudfConsumerButton;
            receiver.HogpReportReceived += OnWudfHogpReport;
            receiver.HogpReleaseAllRequested += OnWudfHogpReleaseAll;
            Action<WudfTapStatus, string> statusHandler = (status, reason) => OnWudfTapStatusChanged(receiver, pid, status, reason);
            receiver.StatusChanged += statusHandler;

            _wudfTapReceivers[pid] = receiver;
            _wudfStatusHandlers[pid] = statusHandler;
            foreach (var config in configs)
            {
                _wudfReceiverHostPids[config.BluetoothAddress] = pid;
                EnvironmentVm.ReportWudfTapDeviceState(
                    config.BluetoothAddress,
                    deviceNames.GetValueOrDefault(config.BluetoothAddress, $"0x{config.BluetoothAddress:X12}"),
                    pid,
                    WudfTapStatus.Starting,
                    "injecting");
            }

            _ = Task.Run(() =>
            {
                var result = receiver.StartAndInject(pid, configs);
                if (result.Succeeded || string.Equals(result.Reason, "remote_load_timeout", StringComparison.Ordinal))
                {
                    lock (_wudfArmedHostPids) _wudfArmedHostPids.Add(pid);
                }
                var activeTargets = receiver.ActiveTargets;
                string addresses = string.Join(",", activeTargets.Select(c => $"0x{c.BluetoothAddress:X12}"));
                AppLogger.Info($"WUDFHost tap start result: hostPid={pid}, addrs={addresses}, kind={result.Kind}, reason={result.Reason}, win32Error={result.Win32Error}, exclusive={activeTargets.Count(c => c.ExclusiveSourceVerified)}, hogpLayout={cachedHogpLayout.HasValue}", "MainViewModel");
                if (!result.Succeeded)
                {
                    RunOnUi(() =>
                    {
                        var failStatus = result.Kind == WudfInjectResultKind.Skipped ? WudfTapStatus.Unavailable : WudfTapStatus.Failed;
                        foreach (ulong address in receiver.ActiveAddresses)
                        {
                            EnvironmentVm.ReportWudfTapDeviceState(
                                address,
                                deviceNames.GetValueOrDefault(address, $"0x{address:X12}"),
                                pid,
                                failStatus,
                                result.Reason,
                                sourceEntryStatus: receiver.SourceEntryStatus,
                                win32Error: result.Win32Error,
                                actualHash: result.ActualHash);
                        }
                        if (_wudfTapReceivers.TryGetValue(pid, out var current) && ReferenceEquals(current, receiver))
                        {
                            DisposeWudfTapHost(pid);
                        }
                    });
                }
            });
        }

        ScheduleMissingWudfHostRecovery(missingHostTargets);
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

    private static bool CanLocateWudfHost(ulong address, Guid? containerId) =>
        WudfHostLocator.TryFindHost(address, containerId, out _, out _);

    private async Task<WudfHostRestartResult> RestartWudfHostDevicesAsync(IReadOnlyList<ulong> addresses)
    {
        if (addresses.Count == 0)
            return new WudfHostRestartResult(false, [], "no_devices");

        var containerLookup = KnownRemotes().ToDictionary(d => d.BluetoothAddress, d => d.ContainerId);
        var claimed = new List<(ulong Address, Guid? ContainerId)>();
        lock (_wudfAutoRecoveryLock)
        {
            foreach (ulong addr in addresses.Distinct())
            {
                if (_wudfAutoRecoveryInFlight.Add(addr))
                {
                    WudfHostRecovery.ResetAutoRecoveryState(addr);
                    claimed.Add((addr, containerLookup.TryGetValue(addr, out var cid) ? cid : null));
                }
            }
        }

        if (claimed.Count == 0)
            return new WudfHostRestartResult(false, [], "recovery_in_progress");

        try
        {
            var restart = await Task.Run(() => WudfHostRecovery.RestartRemoteHidDevices(claimed.Select(c => c.Address))).ConfigureAwait(false);
            if (restart.Success)
            {
                for (int attempt = 0; attempt < 10; attempt++)
                {
                    await Task.Delay(500).ConfigureAwait(false);
                    if (claimed.Any(c => CanLocateWudfHost(c.Address, c.ContainerId)))
                        break;
                }
            }
            return restart;
        }
        finally
        {
            lock (_wudfAutoRecoveryLock)
            {
                foreach (var item in claimed)
                    _wudfAutoRecoveryInFlight.Remove(item.Address);
            }
            RunOnUi(RefreshInputSources);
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
                string deviceName = KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == address)?.DisplayName ?? $"0x{address:X12}";
                EnvironmentVm.ReportWudfTapDeviceState(
                    address,
                    deviceName,
                    hostPid,
                    status,
                    reason,
                    sourceEntryStatus: receiver.SourceEntryStatus);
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

    internal static byte ResolveHogpReportGroup(RemoteModelType model, byte[] report)
    {
        if (report.Length == 0) return 0;
        return model switch
        {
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
            var decoded = definition.DecodeHidReport(report);
            if (!decoded.Recognized) return;

            byte reportGroup = ResolveHogpReportGroup(definition.ModelType, report);
            var groupKey = (address, reportGroup);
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
        var keys = _wudfHogpHeldButtons.Keys.Where(k => k.Address == address).ToArray();
        if (keys.Length == 0)
            return;

        foreach (var key in keys)
        {
            if (!_wudfHogpHeldButtons.Remove(key, out var held) || held.Count == 0)
                continue;

            foreach (var btn in held)
            {
                // A forced release is cancellation, not a short tap. Do not commit a
                // pending click or release a press that belongs to another source.
                if (_activePressSource.TryGetValue((address, btn), out var owner) && owner != InputSource.WudfTap)
                    continue;
                if (_gestures.TryGetValue(address, out var gestures)) gestures.CancelButton(btn);
                StopDirectPassthrough(address, btn);
                HandleDeviceButton(address, btn, false, InputSource.WudfTap);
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
        if (_wudfTapReceivers.Remove(pid, out var receiver))
        {
            receiver.KeyboardButtonEvent -= OnWudfKeyboardButton;
            receiver.ConsumerButtonEvent -= OnWudfConsumerButton;
            receiver.HogpReportReceived -= OnWudfHogpReport;
            receiver.HogpReleaseAllRequested -= OnWudfHogpReleaseAll;
            if (_wudfStatusHandlers.Remove(pid, out var statusHandler))
                receiver.StatusChanged -= statusHandler;
            receiver.Dispose();
            bool shouldDisarm;
            lock (_wudfArmedHostPids) shouldDisarm = _wudfArmedHostPids.Remove(pid);
            if (shouldDisarm && IsWudfTapSupportedHost())
                WudfHostInjector.TryDisarmRuntimeConfig(pid);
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
        foreach (ulong address in _wudfHogpHeldButtons.Keys.Select(k => k.Address).Distinct().ToArray())
            ReleaseWudfHogpHeldButtons(address);
        _wudfReceiverHostPids.Clear();
    }
}
