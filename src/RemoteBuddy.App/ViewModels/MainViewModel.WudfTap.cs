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
    private readonly Dictionary<ulong, WudfHidTapReceiver> _wudfTapReceivers = [];
    private readonly Dictionary<ulong, HashSet<RemoteButton>> _wudfHogpHeldButtons = [];
    private readonly Dictionary<ulong, int> _wudfReceiverHostPids = [];
    private readonly HashSet<ulong> _wudfUnavailableLogged = [];
    private string? _loggedHidOverGattSha256;

    internal Func<ulong, WudfHidTapReceiver?>? WudfTapReceiverOverrideForTest { get; set; }

    private static bool IsWudfTapSupportedHost()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return false;

        string procName = Process.GetCurrentProcess().ProcessName;
        return !procName.Contains("testhost", StringComparison.OrdinalIgnoreCase) &&
               !procName.Contains("vstest", StringComparison.OrdinalIgnoreCase) &&
               !procName.Contains("xunit", StringComparison.OrdinalIgnoreCase);
    }

    internal bool IsVirtualKeyInterceptedByWudfTap(IReadOnlyList<RemoteDevice> ready, int virtualKey)
    {
        var consumers = ready
            .Where(device => ResolveEffectiveRemote(device).Definition.NativeKeys.Values.Any(p => p.VirtualKey == virtualKey))
            .ToArray();
        if (consumers.Length == 0)
            return false;

        bool hasKbdUsage = HidKeyboardUsageMap.TryGetKeyboardUsageForVirtualKey(virtualKey, out byte kbdUsage);
        bool hasConsumerUsage = HidKeyboardUsageMap.TryGetConsumerUsageForVirtualKey(virtualKey, out ushort consumerUsage);
        if (!hasKbdUsage && !hasConsumerUsage)
            return false;

        foreach (var device in consumers)
        {
            var receiver = WudfTapReceiverOverrideForTest?.Invoke(device.BluetoothAddress)
                ?? _wudfTapReceivers.GetValueOrDefault(device.BluetoothAddress);
            if (receiver == null || !receiver.IsActive)
                return false;

            bool intercepted =
                (hasKbdUsage && receiver.ActiveSuppressedKeyboardUsages.Contains(kbdUsage)) ||
                (hasConsumerUsage && receiver.ActiveSuppressedConsumerUsages.Contains(consumerUsage));
            if (!intercepted)
                return false;
        }

        return true;
    }

    private void SyncWudfTapReceivers(IReadOnlyList<RemoteDevice> ready)
    {
        var readyAddresses = ready.Select(d => d.BluetoothAddress).ToHashSet();
        foreach (ulong stale in _wudfTapReceivers.Keys.Where(addr => !readyAddresses.Contains(addr)).ToArray())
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
            AppLogger.Info($"hidovergatt.dll sha256={dllSha256} is not in built-in layout table (no PDB download); UMDF_COPY_IOCTL remains available and ETW fallback is preserved", "MainViewModel");
        }

        foreach (var device in ready)
        {
            ulong address = device.BluetoothAddress;
            string deviceName = device.DisplayName;
            var (_, definition) = ResolveEffectiveRemote(device);
            var mappings = device.Mappings?.ToDictionary(m => m.Button);
            byte[] kbdUsages = HidKeyboardUsageMap.ComputeSuppressedKeyboardUsages(definition, mappings, device.ApplicationButtonProfiles);
            ushort[] consumerUsages = HidKeyboardUsageMap.ComputeSuppressedConsumerUsages(definition);

            if (_wudfTapReceivers.TryGetValue(address, out var existing))
            {
                if (existing.Status is WudfTapStatus.Failed or WudfTapStatus.Idle)
                {
                    DisposeWudfTapReceiver(address);
                }
                else
                {
                    existing.UpdateSuppressedUsages(kbdUsages, consumerUsages);
                    continue;
                }
            }

            if (!WudfHostLocator.TryFindHost(address, device.ContainerId, out var hostTarget, out string locateReason))
            {
                EnvironmentVm.ReportWudfTapDeviceState(address, deviceName, null, WudfTapStatus.Unavailable, locateReason);
                if (_wudfUnavailableLogged.Add(address))
                {
                    AppLogger.Info($"WUDFHost tap unavailable for addr=0x{address:X12}: reason={locateReason}; falling back to ETW/RawInput", "MainViewModel");
                }
                continue;
            }

            if (_wudfReceiverHostPids.ContainsValue(hostTarget.HostPid))
            {
                EnvironmentVm.ReportWudfTapDeviceState(address, deviceName, hostTarget.HostPid, WudfTapStatus.Unavailable, "host_pid_busy");
                if (_wudfUnavailableLogged.Add(address))
                {
                    AppLogger.Info($"WUDFHost PID {hostTarget.HostPid} already hosts an active tap; keeping addr=0x{address:X12} on ETW/RawInput fallback", "MainViewModel");
                }
                continue;
            }

            if (string.IsNullOrEmpty(hostTarget.SourceKey))
            {
                EnvironmentVm.ReportWudfTapDeviceState(address, deviceName, hostTarget.HostPid, WudfTapStatus.Unavailable, "missing_source_key");
                continue;
            }

            bool exclusive = WudfHostLocator.IsHostExclusiveForDevice(hostTarget.HostPid, hostTarget.ContainerId);
            var hogpLayout = definition.Capabilities.UsesGoogleEtwCapture ? cachedHogpLayout : null;
            var config = new WudfTapTargetConfig(
                address,
                hostTarget.SourceKey,
                exclusive,
                kbdUsages,
                consumerUsages,
                hogpLayout);

            var receiver = new WudfHidTapReceiver();
            receiver.KeyboardButtonEvent += OnWudfKeyboardButton;
            receiver.ConsumerButtonEvent += OnWudfConsumerButton;
            receiver.HogpReportReceived += OnWudfHogpReport;
            int pid = hostTarget.HostPid;
            receiver.StatusChanged += (status, reason) => OnWudfTapStatusChanged(receiver, address, pid, status, reason);

            _wudfTapReceivers[address] = receiver;
            _wudfReceiverHostPids[address] = pid;
            EnvironmentVm.ReportWudfTapDeviceState(address, deviceName, pid, WudfTapStatus.Starting, "injecting");

            _ = Task.Run(() =>
            {
                var result = receiver.StartAndInject(pid, config);
                AppLogger.Info($"WUDFHost tap start result: addr=0x{address:X12}, hostPid={pid}, kind={result.Kind}, reason={result.Reason}, win32Error={result.Win32Error}, exclusive={exclusive}, hogpLayout={hogpLayout.HasValue}", "MainViewModel");
                if (!result.Succeeded)
                {
                    RunOnUi(() =>
                    {
                        var failStatus = result.Kind == WudfInjectResultKind.Skipped ? WudfTapStatus.Unavailable : WudfTapStatus.Failed;
                        EnvironmentVm.ReportWudfTapDeviceState(
                            address,
                            deviceName,
                            pid,
                            failStatus,
                            result.Reason,
                            sourceEntryStatus: receiver.SourceEntryStatus,
                            win32Error: result.Win32Error,
                            actualHash: result.ActualHash);
                        if (_wudfTapReceivers.TryGetValue(address, out var current) && ReferenceEquals(current, receiver))
                        {
                            DisposeWudfTapReceiver(address);
                        }
                    });
                }
            });
        }
    }

    private void OnWudfTapStatusChanged(WudfHidTapReceiver receiver, ulong address, int hostPid, WudfTapStatus status, string reason) => RunOnUi(() =>
    {
        AppLogger.Info($"WUDFHost tap status changed: addr=0x{address:X12}, hostPid={hostPid}, status={status}, reason={reason}, sourceEntryStatus={receiver.SourceEntryStatus}", "MainViewModel");
        if (_wudfTapReceivers.TryGetValue(address, out var current) &&
            ReferenceEquals(current, receiver) &&
            !(status == WudfTapStatus.Idle && reason == "stopped"))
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
        var ready = KnownRemotes()
            .DistinctBy(d => d.BluetoothAddress)
            .Where(d => _bluetoothManager.IsDeviceReady(d.BluetoothAddress))
            .ToArray();
        UpdateNativeKeyGuard(ready);
    });

    private void OnWudfKeyboardButton(ulong address, RemoteButton button, bool isDown, bool intercepted)
    {
        RunOnUi(() => HandleDeviceButton(address, button, isDown, InputSource.WudfTap));
    }

    private void OnWudfConsumerButton(ulong address, RemoteButton button, bool isDown, bool intercepted)
    {
        RunOnUi(() => HandleDeviceButton(address, button, isDown, InputSource.WudfTap));
    }

    private void OnWudfHogpReport(ulong address, byte[] report)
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

    private void SyncWudfTapUsagesForReadyDevices()
    {
        if (_wudfTapReceivers.Count == 0) return;

        var ready = KnownRemotes()
            .DistinctBy(d => d.BluetoothAddress)
            .Where(d => _bluetoothManager.IsDeviceReady(d.BluetoothAddress))
            .ToArray();
        foreach (var device in ready)
        {
            if (!_wudfTapReceivers.TryGetValue(device.BluetoothAddress, out var receiver)) continue;
            var (_, definition) = ResolveEffectiveRemote(device);
            var mappings = device.Mappings?.ToDictionary(m => m.Button);
            byte[] kbdUsages = HidKeyboardUsageMap.ComputeSuppressedKeyboardUsages(definition, mappings, device.ApplicationButtonProfiles);
            ushort[] consumerUsages = HidKeyboardUsageMap.ComputeSuppressedConsumerUsages(definition);
            receiver.UpdateSuppressedUsages(kbdUsages, consumerUsages);
        }
        UpdateNativeKeyGuard(ready);
    }

    private void DisposeWudfTapReceiver(ulong address)
    {
        if (_wudfTapReceivers.Remove(address, out var receiver))
        {
            receiver.KeyboardButtonEvent -= OnWudfKeyboardButton;
            receiver.ConsumerButtonEvent -= OnWudfConsumerButton;
            receiver.HogpReportReceived -= OnWudfHogpReport;
            receiver.Dispose();
        }
        _wudfReceiverHostPids.Remove(address);
        _wudfHogpHeldButtons.Remove(address);
        _wudfUnavailableLogged.Remove(address);
        ClearObservedButtonSources(address, InputSource.WudfTap);
    }

    private void DisposeWudfTapReceivers()
    {
        foreach (ulong address in _wudfTapReceivers.Keys.ToArray())
        {
            DisposeWudfTapReceiver(address);
        }
        _wudfReceiverHostPids.Clear();
    }
}
