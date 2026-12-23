// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;

namespace RemoteBuddy.Platform.Windows.Input;

/// <summary>
/// Maps between USB HID Keyboard usages (Page 0x07), Consumer usages (Page 0x0C),
/// Windows virtual-key codes, and <see cref="RemoteButton"/> values for WUDFHost interception.
/// </summary>
public static class HidKeyboardUsageMap
{
    public const byte KeyboardReportId = 0x01;
    public const byte ConsumerReportId = 0x02;
    public const int KeyboardReportLength = 9;
    public const int ConsumerReportLength = 3;

    // USB HID Usage Page 0x07 (Keyboard/Keypad)
    public const byte UsageReturn = 0x28;
    public const byte UsageBackspace = 0x2A;
    public const byte UsageF5 = 0x3E;
    public const byte UsagePageUp = 0x4B;
    public const byte UsagePageDown = 0x4E;
    public const byte UsageRightArrow = 0x4F;
    public const byte UsageLeftArrow = 0x50;
    public const byte UsageDownArrow = 0x51;
    public const byte UsageUpArrow = 0x52;
    public const byte UsageApplication = 0x65;

    // USB HID Usage Page 0x0C (Consumer)
    public const ushort ConsumerPlayPause = 0x00CD;
    public const ushort ConsumerMute = 0x00E2;
    public const ushort ConsumerVolumeUp = 0x00E9;
    public const ushort ConsumerVolumeDown = 0x00EA;
    public const ushort ConsumerAcSearch = 0x0221;
    public const ushort ConsumerAcHome = 0x0223;
    public const ushort ConsumerAcBack = 0x0224;

    public static bool TryGetKeyboardUsage(RemoteButton button, out byte usage)
    {
        usage = button switch
        {
            RemoteButton.Up => UsageUpArrow,
            RemoteButton.Down => UsageDownArrow,
            RemoteButton.Left => UsageLeftArrow,
            RemoteButton.Right => UsageRightArrow,
            RemoteButton.Ok => UsageReturn,
            RemoteButton.PageUp => UsagePageUp,
            RemoteButton.PageDown => UsagePageDown,
            RemoteButton.Delete => UsageBackspace,
            RemoteButton.Menu => UsageApplication,
            _ => 0
        };
        return usage != 0;
    }

    public static bool TryGetKeyboardUsageForVirtualKey(int virtualKey, out byte usage)
    {
        usage = virtualKey switch
        {
            0x26 => UsageUpArrow,
            0x28 => UsageDownArrow,
            0x25 => UsageLeftArrow,
            0x27 => UsageRightArrow,
            0x0D => UsageReturn,
            0x21 => UsagePageUp,
            0x22 => UsagePageDown,
            0x08 => UsageBackspace,
            (int)NativeKeyBehavior.Apps => UsageApplication,
            (int)NativeKeyBehavior.Refresh => UsageF5,
            _ => 0
        };
        return usage != 0;
    }

    public static RemoteButton MapKeyboardUsage(byte usage) => usage switch
    {
        UsageUpArrow => RemoteButton.Up,
        UsageDownArrow => RemoteButton.Down,
        UsageLeftArrow => RemoteButton.Left,
        UsageRightArrow => RemoteButton.Right,
        UsageReturn => RemoteButton.Ok,
        UsagePageUp => RemoteButton.PageUp,
        UsagePageDown => RemoteButton.PageDown,
        UsageBackspace => RemoteButton.Delete,
        UsageApplication => RemoteButton.Menu,
        _ => RemoteButton.None
    };

    public static bool TryGetConsumerUsage(RemoteButton button, out ushort usage)
    {
        usage = button switch
        {
            RemoteButton.PlayPause => ConsumerPlayPause,
            RemoteButton.Mute => ConsumerMute,
            RemoteButton.VolumeUp => ConsumerVolumeUp,
            RemoteButton.VolumeDown => ConsumerVolumeDown,
            RemoteButton.Home => ConsumerAcHome,
            RemoteButton.Back => ConsumerAcBack,
            _ => 0
        };
        return usage != 0;
    }

    public static bool TryGetConsumerUsageForVirtualKey(int virtualKey, out ushort usage)
    {
        usage = virtualKey switch
        {
            (int)NativeKeyBehavior.MediaPlayPause => ConsumerPlayPause,
            (int)NativeKeyBehavior.Mute => ConsumerMute,
            (int)NativeKeyBehavior.VolumeUp => ConsumerVolumeUp,
            (int)NativeKeyBehavior.VolumeDown => ConsumerVolumeDown,
            (int)NativeKeyBehavior.BrowserSearch => ConsumerAcSearch,
            (int)NativeKeyBehavior.BrowserHome => ConsumerAcHome,
            (int)NativeKeyBehavior.BrowserBack => ConsumerAcBack,
            _ => 0
        };
        return usage != 0;
    }

    public static RemoteButton MapConsumerUsage(ushort usage) => usage switch
    {
        ConsumerPlayPause => RemoteButton.PlayPause,
        ConsumerMute => RemoteButton.Mute,
        ConsumerVolumeUp => RemoteButton.VolumeUp,
        ConsumerVolumeDown => RemoteButton.VolumeDown,
        ConsumerAcHome => RemoteButton.Home,
        ConsumerAcBack => RemoteButton.Back,
        _ => RemoteButton.None
    };

    /// <summary>
    /// Extracts active non-zero HID keyboard usage IDs from a 9-byte report ([0x01, mod, reserved, k1..k6]).
    /// </summary>
    public static bool TryReadKeyboardUsages(ReadOnlySpan<byte> report, out HashSet<byte> usages)
    {
        usages = [];
        if (report.Length != KeyboardReportLength || report[0] != KeyboardReportId)
            return false;

        for (int i = 3; i < KeyboardReportLength; i++)
        {
            byte code = report[i];
            if (code != 0)
                usages.Add(code);
        }
        return true;
    }

    /// <summary>
    /// Extracts a 16-bit consumer usage from a 3-byte consumer report ([0x02, lo, hi]).
    /// </summary>
    public static bool TryReadConsumerUsage(ReadOnlySpan<byte> report, out ushort usage)
    {
        usage = 0;
        if (report.Length != ConsumerReportLength || report[0] != ConsumerReportId)
            return false;

        usage = BinaryPrimitives.ReadUInt16LittleEndian(report.Slice(1, 2));
        return true;
    }

    /// <summary>
    /// Computes the set of keyboard HID usages to intercept inside WUDFHost.exe for a remote.
    /// Native keyboard passthrough buttons and Disabled/DirectPassthrough actions stay native
    /// unless marked DirectSuppress in the device definition.
    /// </summary>
    public static byte[] ComputeSuppressedKeyboardUsages(
        IRemoteDefinition definition,
        IReadOnlyDictionary<RemoteButton, ButtonMapping>? mappings,
        IEnumerable<ApplicationButtonProfile>? applicationProfiles = null)
    {
        var result = new SortedSet<byte>();
        bool nativeNav = definition.Capabilities.HasNativeKeyboardNavigation;

        static bool ShouldSuppressAction(ButtonAction action, bool hasNativeNavigation) =>
            action != ButtonAction.Disabled &&
            (!hasNativeNavigation || action != ButtonAction.DirectPassthrough);

        foreach (var (button, policy) in definition.NativeKeys)
        {
            if (policy.Method == NativeKeyMethod.DirectSuppress &&
                TryGetKeyboardUsageForVirtualKey(policy.VirtualKey, out byte policyUsage))
            {
                result.Add(policyUsage);
            }
            else if (TryGetKeyboardUsage(button, out byte buttonUsage) &&
                     policy.Method == NativeKeyMethod.MatchRemoteReport)
            {
                result.Add(buttonUsage);
            }
        }

        if (mappings != null)
        {
            foreach (var (button, mapping) in mappings)
            {
                if (RemoteDevice.IsNativeKeyboardPassthroughButton(definition.ModelType, button) ||
                    !TryGetKeyboardUsage(button, out byte usage))
                    continue;
                if (ShouldSuppressAction(mapping.GetEffectiveAction(ButtonTrigger.SingleClick).Action, nativeNav) ||
                    ShouldSuppressAction(mapping.GetEffectiveAction(ButtonTrigger.DoubleClick).Action, nativeNav) ||
                    ShouldSuppressAction(mapping.GetEffectiveAction(ButtonTrigger.LongPress).Action, nativeNav))
                {
                    result.Add(usage);
                }
            }
        }

        if (applicationProfiles != null)
        {
            foreach (var profile in applicationProfiles)
            {
                foreach (var ov in profile.Overrides ?? [])
                {
                    if (RemoteDevice.IsNativeKeyboardPassthroughButton(definition.ModelType, ov.Button) ||
                        !TryGetKeyboardUsage(ov.Button, out byte usage))
                        continue;
                    if ((ov.SingleClick is { } single && ShouldSuppressAction(single.Action, nativeNav)) ||
                        (ov.DoubleClick is { } dbl && ShouldSuppressAction(dbl.Action, nativeNav)) ||
                        (ov.LongPress is { } lng && ShouldSuppressAction(lng.Action, nativeNav)))
                    {
                        result.Add(usage);
                    }
                }
            }
        }

        return [.. result];
    }

    /// <summary>
    /// Computes the set of consumer HID usages to intercept inside WUDFHost.exe for a remote.
    /// </summary>
    public static ushort[] ComputeSuppressedConsumerUsages(IRemoteDefinition definition)
    {
        var result = new SortedSet<ushort>();
        foreach (var (_, policy) in definition.NativeKeys)
        {
            if (policy.Method is NativeKeyMethod.MatchRemoteReport or NativeKeyMethod.DirectSuppress &&
                TryGetConsumerUsageForVirtualKey(policy.VirtualKey, out ushort usage))
            {
                result.Add(usage);
            }
        }
        return [.. result];
    }
}
