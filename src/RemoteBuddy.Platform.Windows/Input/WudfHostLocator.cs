// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace RemoteBuddy.Platform.Windows.Input;

public readonly record struct WudfHostTarget(
    int HostPid,
    ulong BluetoothAddress,
    Guid ContainerId,
    string SourceKey,
    string ServiceKeyName);

public sealed record WudfRegistryHidNode(
    string ServiceKeyName,
    string InstanceName,
    Guid? ContainerId,
    int? HostPid);

/// <summary>
/// Locates the WUDFHost.exe process hosting a paired BLE HID-over-GATT remote
/// via Windows PnP registry metadata without guessing across shared hosts.
/// </summary>
public static partial class WudfHostLocator
{
    public const string EnumRootKeyPath = @"SYSTEM\CurrentControlSet\Enum";
    public const string BthLeEnumKeyPath = @"SYSTEM\CurrentControlSet\Enum\BTHLEDevice";
    public const string HidServicePrefix = "{00001812-0000-1000-8000-00805f9b34fb}";
    public const string WudfDiagnosticSuffix = @"Device Parameters\WUDFDiagnosticInfo";
    private const string SourceKeyDomain = "RemoteBuddy physical remote v1\0";

    [GeneratedRegex(@"([0-9a-fA-F]{12})$", RegexOptions.CultureInvariant)]
    private static partial Regex TrailingMacRegex();

    public static string ComputeSourceKey(Guid containerId)
    {
        if (containerId == Guid.Empty)
            throw new ArgumentException("Container ID must not be empty.", nameof(containerId));

        byte[] domain = Encoding.ASCII.GetBytes(SourceKeyDomain);
        byte[] canonicalBytes = Convert.FromHexString(containerId.ToString("N"));
        byte[] buffer = new byte[domain.Length + canonicalBytes.Length];
        domain.CopyTo(buffer, 0);
        canonicalBytes.CopyTo(buffer, domain.Length);
        return Convert.ToHexString(SHA256.HashData(buffer)).ToLowerInvariant();
    }

    public static bool TryParseBluetoothAddressSuffix(string serviceKeyName, out ulong bluetoothAddress)
    {
        bluetoothAddress = 0;
        if (string.IsNullOrWhiteSpace(serviceKeyName))
            return false;

        var match = TrailingMacRegex().Match(serviceKeyName);
        if (!match.Success)
            return false;

        return ulong.TryParse(
            match.Groups[1].Value,
            System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture,
            out bluetoothAddress) && bluetoothAddress != 0;
    }

    public static byte[] ToReversedMacBytes(ulong bluetoothAddress)
    {
        byte[] result = new byte[6];
        for (int i = 0; i < 6; i++)
        {
            result[i] = (byte)((bluetoothAddress >> (i * 8)) & 0xFF);
        }
        return result;
    }

    public static bool TryFindHost(
        ulong bluetoothAddress,
        Guid? containerId,
        out WudfHostTarget target,
        out string diagnosticReason)
    {
        if (!OperatingSystem.IsWindows())
        {
            target = default;
            diagnosticReason = "not_windows";
            return false;
        }

        return TryFindHost(EnumerateWindowsHidNodes(), bluetoothAddress, containerId, out target, out diagnosticReason);
    }

    internal static bool TryFindHost(
        IReadOnlyList<WudfRegistryHidNode> nodes,
        ulong bluetoothAddress,
        Guid? containerId,
        out WudfHostTarget target,
        out string diagnosticReason)
    {
        target = default;
        if (bluetoothAddress == 0 && (containerId is null || containerId == Guid.Empty))
        {
            diagnosticReason = "missing_identity";
            return false;
        }

        var candidates = new List<WudfHostTarget>();
        foreach (var node in nodes)
        {
            if (!node.ServiceKeyName.StartsWith(HidServicePrefix, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!TryParseBluetoothAddressSuffix(node.ServiceKeyName, out ulong nodeMac))
                continue;
            if (node.HostPid is not int pid || pid <= 0)
                continue;

            bool macMatches = bluetoothAddress != 0 && nodeMac == bluetoothAddress;
            bool containerMatches = containerId is { } cid && cid != Guid.Empty && node.ContainerId == cid;
            if (!macMatches && !containerMatches)
                continue;
            if (bluetoothAddress != 0 && containerId is { } reqCid && reqCid != Guid.Empty &&
                node.ContainerId is { } nodeCid && nodeCid != Guid.Empty && nodeCid != reqCid)
                continue;

            Guid resolvedContainer = node.ContainerId ?? containerId ?? Guid.Empty;
            string sourceKey = resolvedContainer != Guid.Empty ? ComputeSourceKey(resolvedContainer) : string.Empty;
            candidates.Add(new WudfHostTarget(pid, nodeMac, resolvedContainer, sourceKey, node.ServiceKeyName));
        }

        var distinct = candidates
            .DistinctBy(c => (c.HostPid, c.BluetoothAddress, c.ContainerId))
            .ToArray();

        if (distinct.Length == 0)
        {
            diagnosticReason = "no_matching_host";
            return false;
        }

        if (distinct.Length > 1)
        {
            // Prefer exact ContainerID + MAC match when multiple nodes exist for the same device.
            var exact = distinct
                .Where(c => bluetoothAddress != 0 && c.BluetoothAddress == bluetoothAddress &&
                            containerId is { } cid && cid != Guid.Empty && c.ContainerId == cid)
                .ToArray();
            if (exact.Length == 1)
            {
                target = exact[0];
                diagnosticReason = "matched_exact";
                return true;
            }

            diagnosticReason = "ambiguous_host";
            return false;
        }

        target = distinct[0];
        diagnosticReason = "matched_unique";
        return true;
    }

    public static bool IsHostExclusiveForDevice(int hostPid, Guid containerId)
    {
        if (!OperatingSystem.IsWindows() || hostPid <= 0 || containerId == Guid.Empty)
            return false;

        return IsHostExclusiveForDevice(EnumerateAllWudfNodes(), hostPid, containerId);
    }

    internal static bool IsHostExclusiveForDevice(
        IReadOnlyList<WudfRegistryHidNode> nodes,
        int hostPid,
        Guid containerId)
    {
        if (hostPid <= 0 || containerId == Guid.Empty)
            return false;

        var hostedContainers = new HashSet<Guid>();
        bool sawTarget = false;
        foreach (var node in nodes)
        {
            if (node.HostPid != hostPid)
                continue;
            if (node.ContainerId is not { } cid || cid == Guid.Empty)
                return false;
            hostedContainers.Add(cid);
            if (cid == containerId)
                sawTarget = true;
        }

        return sawTarget && hostedContainers.Count == 1;
    }

    /// <summary>
    /// Reads WUDFDiagnosticInfo\HostPid regardless of whether Windows stored it as
    /// REG_DWORD (Int32) or REG_QWORD (Int64). Windows 11 24H2 writes REG_QWORD,
    /// so matching only Int32 silently skips every HID-over-GATT host.
    /// </summary>
    internal static bool TryReadHostPid(RegistryKey diagnosticKey, out int hostPid)
    {
        hostPid = 0;
        long? raw = diagnosticKey.GetValue("HostPid") switch
        {
            int value => value,
            long value => value,
            _ => null
        };
        if (raw is > 0 and <= int.MaxValue)
        {
            hostPid = (int)raw.Value;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Scans all device nodes across every bus under HKLM\SYSTEM\CurrentControlSet\Enum
    /// so non-HID UMDF drivers sharing the same WUDFHost.exe PID prevent an unsafe exclusive claim.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static List<WudfRegistryHidNode> EnumerateAllWudfNodes()
    {
        var result = new List<WudfRegistryHidNode>();
        try
        {
            using var enumRoot = Registry.LocalMachine.OpenSubKey(EnumRootKeyPath);
            if (enumRoot == null) return result;

            foreach (string busName in enumRoot.GetSubKeyNames())
            {
                using var busKey = enumRoot.OpenSubKey(busName);
                if (busKey == null) continue;

                foreach (string deviceName in busKey.GetSubKeyNames())
                {
                    using var deviceKey = busKey.OpenSubKey(deviceName);
                    if (deviceKey == null) continue;

                    foreach (string instanceName in deviceKey.GetSubKeyNames())
                    {
                        using var instanceKey = deviceKey.OpenSubKey(instanceName);
                        if (instanceKey == null) continue;

                        using var diagKey = instanceKey.OpenSubKey(WudfDiagnosticSuffix);
                        if (diagKey == null || !TryReadHostPid(diagKey, out int rawPid))
                            continue;

                        Guid? containerId = null;
                        if (instanceKey.GetValue("ContainerID") is string rawContainer &&
                            Guid.TryParse(rawContainer, out var parsedContainer) &&
                            parsedContainer != Guid.Empty)
                        {
                            containerId = parsedContainer;
                        }

                        result.Add(new WudfRegistryHidNode($"{busName}\\{deviceName}", instanceName, containerId, rawPid));
                    }
                }
            }
        }
        catch
        {
            // Return empty so exclusivity fails closed if the full Enum scan cannot complete.
            return [];
        }

        return result;
    }

    [SupportedOSPlatform("windows")]
    internal static List<WudfRegistryHidNode> EnumerateWindowsHidNodes()
    {
        var result = new List<WudfRegistryHidNode>();
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(BthLeEnumKeyPath);
            if (root == null) return result;

            foreach (string serviceName in root.GetSubKeyNames())
            {
                if (!serviceName.StartsWith(HidServicePrefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                using var serviceKey = root.OpenSubKey(serviceName);
                if (serviceKey == null) continue;

                foreach (string instanceName in serviceKey.GetSubKeyNames())
                {
                    Guid? containerId = null;
                    int? hostPid = null;

                    using var instanceKey = serviceKey.OpenSubKey(instanceName);
                    if (instanceKey == null) continue;

                    if (instanceKey.GetValue("ContainerID") is string rawContainer &&
                        Guid.TryParse(rawContainer, out var parsedContainer) &&
                        parsedContainer != Guid.Empty)
                    {
                        containerId = parsedContainer;
                    }

                    using var diagKey = instanceKey.OpenSubKey(WudfDiagnosticSuffix);
                    if (diagKey != null && TryReadHostPid(diagKey, out int rawPid))
                    {
                        hostPid = rawPid;
                    }

                    result.Add(new WudfRegistryHidNode(serviceName, instanceName, containerId, hostPid));
                }
            }
        }
        catch
        {
            // Registry errors are surfaced as no_matching_host by the caller with fallback.
        }

        return result;
    }
}
