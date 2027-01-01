// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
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
    internal const int MaxAutoRecoveryAttempts = 2;
    private const string SafeInstanceIdPrefix = @"BTHLEDevice\{00001812-0000-1000-8000-00805f9b34fb}_";
    private static readonly Dictionary<ulong, (DateTimeOffset LastAttempt, int AttemptCount)> AutoRecoveryStates = [];
    private static readonly Dictionary<ulong, (int LastHostPid, DateTimeOffset LastAttempt, int AttemptCount)> ExclusiveHostRecoveryStates = [];
    private static readonly object AttemptLock = new();

    /// <summary>Test seam for pnputil invocation; never set in production.</summary>
    internal static Func<string, (int ExitCode, string Output)>? PnputilRunnerOverride { get; set; }

    /// <summary>Test seam for elevation checks; never set in production.</summary>
    internal static Func<bool>? IsAdministratorOverride { get; set; }

    [SupportedOSPlatform("windows")]
    public static bool TryFindHidInstanceId(ulong bluetoothAddress, out string instanceId, Guid? containerId = null)
    {
        instanceId = string.Empty;
        if (!OperatingSystem.IsWindows() || bluetoothAddress == 0)
            return false;

        return TryFindHidInstanceId(WudfHostLocator.EnumerateWindowsHidNodes(), bluetoothAddress, out instanceId, containerId);
    }

    internal static bool TryFindHidInstanceId(
        IReadOnlyList<WudfRegistryHidNode> nodes,
        ulong bluetoothAddress,
        out string instanceId,
        Guid? containerId = null)
    {
        instanceId = string.Empty;
        if (bluetoothAddress == 0)
            return false;

        string busLeaf = WudfHostLocator.BthLeEnumKeyPath.Split('\\')[^1];
        string? fallbackCandidate = null;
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

            if (containerId is { } cid && cid != Guid.Empty && node.ContainerId == cid)
            {
                instanceId = candidate;
                return true;
            }
            fallbackCandidate ??= candidate;
        }

        if (fallbackCandidate != null)
        {
            instanceId = fallbackCandidate;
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
            if (!AutoRecoveryStates.TryGetValue(bluetoothAddress, out var state))
                return true;
            if (state.AttemptCount >= MaxAutoRecoveryAttempts)
                return false;
            var cooldown = TimeSpan.FromSeconds(AutoRecoveryCooldownSeconds * (1L << (state.AttemptCount - 1)));
            return now - state.LastAttempt >= cooldown;
        }
    }

    public static void RecordAutoRecoveryAttempt(ulong bluetoothAddress, DateTimeOffset now)
    {
        lock (AttemptLock)
        {
            int nextCount = AutoRecoveryStates.TryGetValue(bluetoothAddress, out var state)
                ? state.AttemptCount + 1
                : 1;
            AutoRecoveryStates[bluetoothAddress] = (now, nextCount);
        }
    }

    public static void ResetAutoRecoveryState(ulong bluetoothAddress)
    {
        lock (AttemptLock)
        {
            AutoRecoveryStates.Remove(bluetoothAddress);
        }
    }

    /// <summary>
    /// Returns true when a single PnP restart is allowed for an exclusive WUDFHost PID that
    /// hit stale_gadget_loaded or gadget_connect_timeout. Tracked separately from missing-host
    /// recovery so rediscovering the same PID does not reset the guard and loop.
    /// </summary>
    public static bool CanAttemptExclusiveHostRecovery(ulong bluetoothAddress, int hostPid, DateTimeOffset now)
    {
        if (bluetoothAddress == 0 || hostPid <= 0)
            return false;

        lock (AttemptLock)
        {
            if (!ExclusiveHostRecoveryStates.TryGetValue(bluetoothAddress, out var state))
                return true;
            if (state.LastHostPid == hostPid)
                return false;
            if (state.AttemptCount >= MaxAutoRecoveryAttempts)
                return false;
            var cooldown = TimeSpan.FromSeconds(AutoRecoveryCooldownSeconds * (1L << (state.AttemptCount - 1)));
            return now - state.LastAttempt >= cooldown;
        }
    }

    public static void RecordExclusiveHostRecoveryAttempt(ulong bluetoothAddress, int hostPid, DateTimeOffset now)
    {
        if (bluetoothAddress == 0 || hostPid <= 0)
            return;

        lock (AttemptLock)
        {
            int nextCount = ExclusiveHostRecoveryStates.TryGetValue(bluetoothAddress, out var state)
                ? state.AttemptCount + 1
                : 1;
            ExclusiveHostRecoveryStates[bluetoothAddress] = (hostPid, now, nextCount);
        }
    }

    public static void ResetExclusiveHostRecoveryState(ulong bluetoothAddress)
    {
        lock (AttemptLock)
        {
            ExclusiveHostRecoveryStates.Remove(bluetoothAddress);
        }
    }

    internal static void ClearAutoRecoveryHistoryForTest()
    {
        lock (AttemptLock)
        {
            AutoRecoveryStates.Clear();
            ExclusiveHostRecoveryStates.Clear();
        }
    }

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
            string pnputilPath = Path.Combine(Environment.SystemDirectory, "pnputil.exe");
            var psi = new ProcessStartInfo(pnputilPath, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var process = Process.Start(psi);
            if (process == null)
                return (-1, "pnputil_start_failed");

            var stdoutBuilder = new StringBuilder();
            var stderrBuilder = new StringBuilder();
            process.OutputDataReceived += (_, e) => { if (e.Data != null) stdoutBuilder.AppendLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data != null) stderrBuilder.AppendLine(e.Data); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            if (!process.WaitForExit(30000))
            {
                try { process.Kill(); } catch { }
                return (-1, "pnputil_timeout");
            }
            // Flush asynchronous stdout/stderr event handlers before reading the builders.
            process.WaitForExit();
            string stdout = stdoutBuilder.ToString().Trim();
            string stderr = stderrBuilder.ToString().Trim();
            return (process.ExitCode, string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout} {stderr}".Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
