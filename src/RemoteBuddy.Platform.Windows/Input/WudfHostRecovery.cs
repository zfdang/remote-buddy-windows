// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Runtime.Versioning;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Platform.Windows.Bluetooth;

namespace RemoteBuddy.Platform.Windows.Input;

public sealed record WudfHostRestartResult(
    bool Success,
    IReadOnlyList<string> RestartedInstanceIds,
    string? Error = null);

/// <summary>
/// Recovers BLE HID-over-GATT UMDF host bindings by restarting the Windows device node
/// with pnputil when WUDFDiagnosticInfo\HostPid is missing (no_matching_host).
/// </summary>
public static class WudfHostRecovery
{
    internal const int AutoRecoveryCooldownSeconds = 90;
    private const string SafeInstanceIdPrefix = @"BTHLEDevice\{00001812-0000-1000-8000-00805f9b34fb}_";
    private static readonly Dictionary<ulong, DateTimeOffset> LastAutoRecoveryAttempts = [];
    private static readonly object AttemptLock = new();

    /// <summary>Test seam for pnputil invocation; never set in production.</summary>
    internal static Func<string, (int ExitCode, string Output)>? PnputilRunnerOverride { get; set; }

    /// <summary>Test seam for elevation checks; never set in production.</summary>
    internal static Func<bool>? IsAdministratorOverride { get; set; }

    [SupportedOSPlatform("windows")]
    public static bool TryFindHidInstanceId(ulong bluetoothAddress, out string instanceId)
    {
        instanceId = string.Empty;
        if (!OperatingSystem.IsWindows() || bluetoothAddress == 0)
            return false;

        return TryFindHidInstanceId(WudfHostLocator.EnumerateWindowsHidNodes(), bluetoothAddress, out instanceId);
    }

    internal static bool TryFindHidInstanceId(
        IReadOnlyList<WudfRegistryHidNode> nodes,
        ulong bluetoothAddress,
        out string instanceId)
    {
        instanceId = string.Empty;
        if (bluetoothAddress == 0)
            return false;

        string busLeaf = WudfHostLocator.BthLeEnumKeyPath.Split('\\')[^1];
        foreach (var node in nodes)
        {
            if (!node.ServiceKeyName.StartsWith(WudfHostLocator.HidServicePrefix, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!WudfHostLocator.TryParseBluetoothAddressSuffix(node.ServiceKeyName, out ulong nodeMac) ||
                nodeMac != bluetoothAddress)
                continue;

            string candidate = $"{busLeaf}\\{node.ServiceKeyName}\\{node.InstanceName}";
            if (!IsSafeInstanceId(candidate))
                continue;

            instanceId = candidate;
            return true;
        }

        return false;
    }

    internal static bool IsSafeInstanceId(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId) ||
            !instanceId.StartsWith(SafeInstanceIdPrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        foreach (char c in instanceId)
        {
            if (!char.IsLetterOrDigit(c) && c is not ('&' or '\\' or '{' or '}' or '-' or '_'))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Returns true when an automatic recovery is allowed for this address. Callers must
    /// record the attempt via <see cref="RecordAutoRecoveryAttempt"/> before starting work.
    /// </summary>
    public static bool CanAttemptAutoRecovery(ulong bluetoothAddress, DateTimeOffset now)
    {
        lock (AttemptLock)
        {
            return !LastAutoRecoveryAttempts.TryGetValue(bluetoothAddress, out var last) ||
                   now - last >= TimeSpan.FromSeconds(AutoRecoveryCooldownSeconds);
        }
    }

    public static void RecordAutoRecoveryAttempt(ulong bluetoothAddress, DateTimeOffset now)
    {
        lock (AttemptLock)
        {
            LastAutoRecoveryAttempts[bluetoothAddress] = now;
        }
    }

    internal static void ClearAutoRecoveryHistoryForTest() => LastAutoRecoveryAttempts.Clear();

    public static WudfHostRestartResult RestartHidDevice(string instanceId)
    {
        if (!OperatingSystem.IsWindows())
            return new(false, [], "not_windows");
        if (!(IsAdministratorOverride?.Invoke() ?? BluetoothAdapterHelper.IsAdministrator()))
            return new(false, [], "elevation_required");
        if (!IsSafeInstanceId(instanceId))
            return new(false, [], "invalid_instance_id");

        var (exitCode, output) = RunPnputil($"/restart-device \"{instanceId}\"");
        if (exitCode != 0)
        {
            AppLogger.Warn($"WUDFHostRecovery: pnputil /restart-device failed for {instanceId} (exit={exitCode}): {output}", "WudfHostRecovery");
            return new(false, [], $"pnputil_exit_{exitCode}");
        }

        AppLogger.Info($"WUDFHostRecovery: restarted HID device node {instanceId}", "WudfHostRecovery");
        return new(true, [instanceId]);
    }

    public static WudfHostRestartResult RestartRemoteHidDevices(IEnumerable<ulong> bluetoothAddresses)
    {
        var addresses = bluetoothAddresses.Distinct().ToArray();
        if (addresses.Length == 0)
            return new(false, [], "no_devices");

        var restarted = new List<string>();
        string? firstError = null;
        int resolvedCount = 0;

        foreach (ulong address in addresses)
        {
            if (!TryFindHidInstanceId(address, out string instanceId))
            {
                firstError ??= "device_not_found";
                continue;
            }
            resolvedCount++;
            var result = RestartHidDevice(instanceId);
            if (result.Success)
            {
                restarted.AddRange(result.RestartedInstanceIds);
            }
            else
            {
                firstError ??= result.Error;
            }
        }

        if (restarted.Count == 0)
            return new(false, [], firstError ?? "device_not_found");

        return new(true, restarted, resolvedCount > restarted.Count ? "partial" : null);
    }

    private static (int ExitCode, string Output) RunPnputil(string arguments)
    {
        if (PnputilRunnerOverride is { } runner)
            return runner(arguments);

        try
        {
            var psi = new ProcessStartInfo("pnputil", arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var process = Process.Start(psi);
            if (process == null)
                return (-1, "pnputil_start_failed");

            string stdout = process.StandardOutput.ReadToEnd();
            string stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(30000))
            {
                try { process.Kill(); } catch { }
                return (-1, "pnputil_timeout");
            }
            return (process.ExitCode, string.IsNullOrWhiteSpace(stderr) ? stdout.Trim() : (stdout + " " + stderr).Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
