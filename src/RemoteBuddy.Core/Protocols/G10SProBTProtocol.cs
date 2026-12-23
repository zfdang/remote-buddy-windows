// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Protocols;

/// <summary>
/// Protocol parser for the G10S Pro BT (G10_REMOTE) BLE air-mouse voice remote.
/// Shares VID/PID 0x620A:0x0407 with the T1 remote, so identification relies on
/// Bluetooth device name and HID path keywords rather than bare PnP ID.
/// </summary>
public static class G10SProBTProtocol
{
    public const ushort VendorId = 0x620A;
    public const ushort ProductId = 0x0407;

    public const byte KeyboardReportId = 0x01;
    public const byte ConsumerReportId = 0x02;
    public const byte SystemControlReportId = 0x03;
    public const byte MouseReportId = 0x04;
    public const byte VendorReportId = 0x5A;

    public const byte VoiceHoldUsage = 0xAA;
    public const ushort VoiceSearchConsumerUsage = 0x0221;
    public const byte SystemPowerDownUsage = 0x81;

    private static readonly HashSet<string> KnownNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "g10_remote",
        "g10-remote",
        "g10 remote",
        "g10s pro bt",
        "g10s pro",
        "g10s-pro-bt",
        "g10s_pro_bt"
    };

    public static bool IsCandidate(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        string trimmed = name.Trim();
        return KnownNames.Contains(trimmed);
    }

    public static bool TryParseReport(ReadOnlySpan<byte> report, out List<RemoteButton> buttons, out bool voiceHoldPressed)
    {
        buttons = [];
        voiceHoldPressed = false;
        if (report.IsEmpty) return false;

        // Report 1: Keyboard (8-byte raw or 9-byte with leading Report ID 0x01)
        if (report.Length == 9 && report[0] == KeyboardReportId)
        {
            return ParseKeyboardPayload(report[1..], out buttons, out voiceHoldPressed);
        }
        if (report.Length == 8)
        {
            return ParseKeyboardPayload(report, out buttons, out voiceHoldPressed);
        }

        // Report 2: Consumer Control (3-byte or 5-byte with leading Report ID 0x02, or 2-byte raw)
        if (report.Length is 3 or 5 && report[0] == ConsumerReportId)
        {
            ushort usage = BinaryPrimitives.ReadUInt16LittleEndian(report[1..]);
            return ParseConsumerUsage(usage, out buttons);
        }
        if (report.Length == 2 && report[0] != SystemControlReportId)
        {
            ushort usage = BinaryPrimitives.ReadUInt16LittleEndian(report);
            return ParseConsumerUsage(usage, out buttons);
        }

        // Report 3: System Control (2-byte with leading Report ID 0x03, or 1-byte raw)
        if (report.Length == 2 && report[0] == SystemControlReportId)
        {
            ParseSystemControlPayload(report[1], out buttons);
            return true;
        }
        if (report.Length == 1)
        {
            ParseSystemControlPayload(report[0], out buttons);
            return true;
        }

        // Report 4 (Air Mouse) and 0x5A (Vendor) are intentionally ignored so held button state is preserved.
        return false;
    }

    private static bool ParseKeyboardPayload(ReadOnlySpan<byte> payload, out List<RemoteButton> buttons, out bool voiceHoldPressed)
    {
        buttons = [];
        voiceHoldPressed = false;
        if (payload.Length < 8) return false;

        // Bytes 2..7 are the 6-key rollover HID usage array.
        for (int i = 2; i < 8; i++)
        {
            byte usage = payload[i];
            if (usage == 0x00) continue;

            if (usage == VoiceHoldUsage)
            {
                voiceHoldPressed = true;
                continue;
            }

            if (TryMapKeyboardUsage(usage, out var button) && !buttons.Contains(button))
            {
                buttons.Add(button);
            }
        }

        return true;
    }

    public static bool TryMapKeyboardUsage(byte usage, out RemoteButton button)
    {
        button = usage switch
        {
            0x28 => RemoteButton.Ok,
            0x4F => RemoteButton.Right,
            0x50 => RemoteButton.Left,
            0x51 => RemoteButton.Down,
            0x52 => RemoteButton.Up,
            0x65 => RemoteButton.Menu,
            0x4B => RemoteButton.PageUp,
            0x4E => RemoteButton.PageDown,
            0x2A => RemoteButton.Delete,
            _ => RemoteButton.None
        };
        return button != RemoteButton.None;
    }

    public static bool TryMapConsumerUsage(ushort usage, out RemoteButton button)
    {
        button = usage switch
        {
            0x0224 => RemoteButton.Back,
            0x0223 => RemoteButton.Home,
            0x00E2 => RemoteButton.Mute,
            0x00E9 => RemoteButton.VolumeUp,
            0x00EA => RemoteButton.VolumeDown,
            0x00CD => RemoteButton.PlayPause,
            _ => RemoteButton.None
        };
        return button != RemoteButton.None;
    }

    private static bool ParseConsumerUsage(ushort usage, out List<RemoteButton> buttons)
    {
        buttons = [];
        if (usage == 0x0000)
        {
            return true;
        }
        if (usage == VoiceSearchConsumerUsage)
        {
            // Voice button sends AC Search (0x0221) alongside ATVV AUDIO_START;
            // ignore in HID button decoder so held ordinary buttons are not cleared.
            return false;
        }
        if (TryMapConsumerUsage(usage, out var button))
        {
            buttons.Add(button);
            return true;
        }
        return false;
    }

    private static void ParseSystemControlPayload(byte value, out List<RemoteButton> buttons)
    {
        buttons = [];
        if ((value & 0x01) != 0 || value == SystemPowerDownUsage)
        {
            buttons.Add(RemoteButton.Power);
        }
    }
}
