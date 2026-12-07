// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Protocols;

/// <summary>
/// Compact BLE HID report protocol observed on ZTKA-IR57 G9N9N-shell compatibles
/// (18D1:9451, Telink firmware). Ordinary keys use 2-byte codes (0x01-0x0D) on
/// Report ID 2 and 6-byte volume reports (0x01/0x02) on Report ID 1. This is
/// distinct from the indexed/consumer-usage layout used by G9N9N and GY3LE.
/// </summary>
public static class ZTKAIR57Protocol
{
    public const string DisModelNumber = "ZTKA-IR57";

    public static readonly IReadOnlyDictionary<ushort, RemoteButton> Report2Buttons =
        new Dictionary<ushort, RemoteButton>
        {
            [0x0001] = RemoteButton.Up,
            [0x0002] = RemoteButton.Down,
            [0x0003] = RemoteButton.Left,
            [0x0004] = RemoteButton.Right,
            [0x0005] = RemoteButton.Ok,
            [0x0006] = RemoteButton.Back,
            [0x0007] = RemoteButton.Home,
            [0x0009] = RemoteButton.Mute,
            [0x000A] = RemoteButton.YouTube,
            [0x000B] = RemoteButton.Netflix,
            [0x000C] = RemoteButton.Power,
            [0x000D] = RemoteButton.Input,
        };

    public static readonly IReadOnlyDictionary<byte, RemoteButton> Report1VolumeButtons =
        new Dictionary<byte, RemoteButton>
        {
            [0x01] = RemoteButton.VolumeUp,
            [0x02] = RemoteButton.VolumeDown,
        };

    public static bool IsMatchingModelNumber(string? raw)
    {
        if (raw is null) return false;
        string normalized = raw.Replace("\0", string.Empty).Trim();
        return normalized.Equals(DisModelNumber, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Decodes a ZTKA-IR57 Report ID 1 (6-byte volume) or Report ID 2 (2-byte key)
    /// payload. Returns null when the shape or key code does not match ZTKA-IR57 so
    /// callers can fall back to standard G9N9N/GY3LE decoding.
    /// </summary>
    public static List<RemoteButton>? TryDecodeReport(ReadOnlySpan<byte> data, bool payloadOnly = false)
    {
        ReadOnlySpan<byte> bytes = data;
        if (bytes.IsEmpty) return null;

        byte reportId = bytes[0];
        if (!payloadOnly && (reportId == 1 || reportId == 2))
        {
            bytes = bytes[1..];
        }
        else if (payloadOnly)
        {
            // With payloadOnly the caller must tell us the report ID; infer from length:
            // 6 bytes -> volume report, 2 bytes -> key report.
            reportId = bytes.Length == 6 ? (byte)1 : (byte)2;
        }

        if (reportId == 1)
        {
            if (bytes.Length != 6 || !bytes.ToArray().All(b => b == 0 || Report1VolumeButtons.ContainsKey(b)))
                return null;
            var volumeButtons = new List<RemoteButton>();
            foreach (byte b in bytes)
            {
                if (b != 0 && Report1VolumeButtons.TryGetValue(b, out var button) && !volumeButtons.Contains(button))
                    volumeButtons.Add(button);
            }
            return volumeButtons;
        }

        if (reportId == 2)
        {
            if (bytes.Length != 2) return null;
            ushort code = (ushort)(bytes[0] | (bytes[1] << 8));
            if (code == 0) return []; // universal release
            return Report2Buttons.TryGetValue(code, out var button) ? [button] : null;
        }

        return null;
    }

    /// <summary>
    /// Windows ETW payloads may be 2-byte (key code) or 3-byte ([0x02, lo, hi]).
    /// Decode only the shapes ZTKA-IR57 is known to emit.
    /// </summary>
    public static bool TryDecodeEtwPayload(
        ReadOnlySpan<byte> report,
        out RemoteButton button,
        out bool isDown)
    {
        button = RemoteButton.None;
        isDown = false;
        if (report.Length == 2)
        {
            ushort code = (ushort)(report[0] | (report[1] << 8));
            if (code == 0)
            {
                isDown = false;
                return true;
            }
            if (!Report2Buttons.TryGetValue(code, out button)) return false;
            isDown = true;
            return true;
        }
        if (report.Length == 3 && report[0] == 0x02)
        {
            ushort code = (ushort)(report[1] | (report[2] << 8));
            if (code == 0)
            {
                isDown = false;
                return true;
            }
            if (!Report2Buttons.TryGetValue(code, out button)) return false;
            isDown = true;
            return true;
        }
        return false;
    }
}
