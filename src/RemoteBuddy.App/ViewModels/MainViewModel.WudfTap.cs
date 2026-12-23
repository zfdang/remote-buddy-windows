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
    private readonly Dictionary<ulong, HashSet<RemoteButton>> _wudfHogpHeldButtons = [];
    private readonly Dictionary<ulong, int> _wudfReceiverHostPids = [];
    private readonly HashSet<ulong> _wudfUnavailableLogged = [];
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
        foreach (var device in ready)
        {
            ulong address = device.BluetoothAddress;
            var (_, definition) = ResolveEffectiveRemote(device);
            var mappings = device.Mappings?.ToDictionary(m => m.Button);
            byte[] kbdUsages = HidKeyboardUsageMap.ComputeSuppressedKeyboardUsages(definition, mappings, device.ApplicationButtonProfiles);
            ushort[] consumerUsages = HidKeyboardUsageMap.ComputeSuppressedConsumerUsages(definition, mappings, device.ApplicationButtonProfiles);

            if (!WudfHostLocator.TryFindHost(address, device.ContainerId, out var hostTarget, out string locateReason))
            {
                EnvironmentVm.ReportWudfTapDeviceState(address, device.DisplayName, null, WudfTapStatus.Unavailable, locateReason);
                if (_wudfUnavailableLogged.Add(address))
                {
                    AppLogger.Info($"WUDFHost tap unavailable for addr=0x{address:X12}: reason={locateReason}; falling back to RawInput/HID", "MainViewModel");
                }
                continue;
            }

            if (string.IsNullOrEmpty(hostTarget.SourceKey))
            {
                EnvironmentVm.ReportWudfTapDeviceState(address, device.DisplayName, hostTarget.HostPid, WudfTapStatus.Unavailable, "missing_source_key");
                continue;
            }

            bool exclusive = WudfHostLocator.IsHostExclusiveForDevice(hostTarget.HostPid, hostTarget.ContainerId);
            var config = new WudfTapTargetConfig(
                address,
                hostTarget.SourceKey,
                exclusive,
                kbdUsages,
                consumerUsages,
                cachedHogpLayout);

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
            receiver.DefinitionResolver = address =>
                KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == address) is { } resolvedDevice
                    ? ResolveEffectiveRemote(resolvedDevice).Definition
                    : null;
            receiver.KeyboardButtonEvent += OnWudfKeyboardButton;
            receiver.ConsumerButtonEvent += OnWudfConsumerButton;
            receiver.HogpReportReceived += OnWudfHogpReport;
            receiver.HogpReleaseAllRequested += OnWudfHogpReleaseAll;
            receiver.StatusChanged += (status, reason) => OnWudfTapStatusChanged(receiver, pid, status, reason);

            _wudfTapReceivers[pid] = receiver;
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
                string addresses = string.Join(",", configs.Select(c => $"0x{c.BluetoothAddress:X12}"));
                AppLogger.Info($"WUDFHost tap start result: hostPid={pid}, addrs={addresses}, kind={result.Kind}, reason={result.Reason}, win32Error={result.Win32Error}, exclusive={configs.Count(c => c.ExclusiveSourceVerified)}, hogpLayout={cachedHogpLayout.HasValue}", "MainViewModel");
                if (!result.Succeeded)
                {
                    RunOnUi(() =>
                    {
                        var failStatus = result.Kind == WudfInjectResultKind.Skipped ? WudfTapStatus.Unavailable : WudfTapStatus.Failed;
                        foreach (var config in configs)
                        {
                            EnvironmentVm.ReportWudfTapDeviceState(
                                config.BluetoothAddress,
                                deviceNames.GetValueOrDefault(config.BluetoothAddress, $"0x{config.BluetoothAddress:X12}"),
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
        RunOnUi(() => HandleDeviceButton(address, button, isDown, InputSource.WudfTap));
    }

    private void OnWudfConsumerButton(ulong address, RemoteButton button, bool isDown, bool intercepted)
    {
        RunOnUi(() => HandleDeviceButton(address, button, isDown, InputSource.WudfTap));
    }

    internal void OnWudfHogpReport(ulong address, byte[] report)
    {
        RunOnUi(() =>
        {
            var device = KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == address);
            if (device == null) return;

            var (_, definition) = ResolveEffectiveRemote(device);
            var decoded = definition.DecodeHidReport(report);
            if (!decoded.Recognized) return;

            if (!_wudfHogpHeldButtons.TryGetValue(address, out var held))
            {
                held = [];
                _wudfHogpHeldButtons[address] = held;
            }

            var current = new HashSet<RemoteButton>(decoded.Buttons);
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

    private void OnWudfHogpReleaseAll(ulong address)
    {
        RunOnUi(() => ReleaseWudfHogpHeldButtons(address));
    }

    private void ReleaseWudfHogpHeldButtons(ulong address)
    {
        if (!_wudfHogpHeldButtons.Remove(address, out var held) || held.Count == 0)
            return;

        foreach (var btn in held.ToArray())
        {
            HandleDeviceButton(address, btn, false, InputSource.WudfTap);
        }
    }

    private void SyncWudfTapUsagesForReadyDevices()
    {
        if (_wudfTapReceivers.Count == 0) return;

        var ready = KnownRemotes()
            .DistinctBy(d => d.BluetoothAddress)
            .Where(d => _bluetoothManager.IsDeviceReady(d.BluetoothAddress))
            .ToArray();
        foreach (var (pid, receiver) in _wudfTapReceivers)
        {
            var updated = new List<WudfTapTargetConfig>();
            foreach (var target in receiver.ActiveTargets)
            {
                var device = ready.FirstOrDefault(d => d.BluetoothAddress == target.BluetoothAddress);
                if (device == null)
                {
                    updated.Add(target);
                    continue;
                }
                var (_, definition) = ResolveEffectiveRemote(device);
                var mappings = device.Mappings?.ToDictionary(m => m.Button);
                updated.Add(target with
                {
                    SuppressedKeyboardUsages = HidKeyboardUsageMap.ComputeSuppressedKeyboardUsages(definition, mappings, device.ApplicationButtonProfiles),
                    SuppressedConsumerUsages = HidKeyboardUsageMap.ComputeSuppressedConsumerUsages(definition, mappings, device.ApplicationButtonProfiles)
                });
            }
            if (updated.Count > 0) receiver.UpdateTargets(updated);
        }
    }

    private void DisposeWudfTapReceiver(ulong address)
    {
        if (!_wudfReceiverHostPids.TryGetValue(address, out int pid))
        {
            _wudfUnavailableLogged.Remove(address);
            return;
        }
        _wudfReceiverHostPids.Remove(address);
        if (_wudfTapReceivers.TryGetValue(pid, out var receiver))
        {
            if (_wudfReceiverHostPids.Any(pair => pair.Value == pid))
                receiver.RemoveTarget(address);
            else
                DisposeWudfTapHost(pid);
        }
        ReleaseWudfHogpHeldButtons(address);
        _wudfUnavailableLogged.Remove(address);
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
            receiver.Dispose();
        }
        foreach (ulong address in _wudfReceiverHostPids.Where(pair => pair.Value == pid).Select(pair => pair.Key).ToArray())
        {
            _wudfReceiverHostPids.Remove(address);
            ReleaseWudfHogpHeldButtons(address);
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
        _wudfReceiverHostPids.Clear();
    }
}
