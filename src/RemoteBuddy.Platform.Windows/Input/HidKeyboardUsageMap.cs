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
        UsageF5 => RemoteButton.Voice,
        _ => RemoteButton.None
    };

    /// <summary>
    /// Resolves a 1-byte keyboard usage for a specific remote definition, including
    /// vendor-private codes such as Xiaomi's 0xF1 Back and 0x80/0x81 volume keys.
    /// </summary>
    public static RemoteButton MapKeyboardUsage(IRemoteDefinition definition, byte usage)
    {
        if (definition.ModelType is RemoteModelType.XiaomiRC001 or RemoteModelType.XiaomiRC003 &&
            Core.Protocols.XiaomiProtocol.KeyboardUsages.TryGetValue(usage, out var protocolButton) &&
            protocolButton != RemoteButton.None)
        {
            return protocolButton;
        }

        return MapKeyboardUsage(usage);
    }

    /// <summary>
    /// Fallback for Hook keyboard reports when no device definition resolver is available:
    /// standard HID usages first, then vendor-private Xiaomi codes that cannot collide
    /// with <see cref="MapKeyboardUsage(byte)"/>.
    /// </summary>
    public static RemoteButton MapKeyboardUsageWithVendorFallback(byte usage)
    {
        var standard = MapKeyboardUsage(usage);
        if (standard != RemoteButton.None) return standard;

        if (usage is 0xF1 or 0x4A or 0x80 or 0x81 or 0x35 or 0x66 &&
            Core.Protocols.XiaomiProtocol.KeyboardUsages.TryGetValue(usage, out var protocolButton))
        {
            return protocolButton;
        }

        return RemoteButton.None;
    }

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
        ConsumerAcSearch => RemoteButton.Voice,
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

    private static bool ShouldSuppressAction(ButtonAction action) =>
        action is not (ButtonAction.DirectPassthrough or ButtonAction.Disabled);

    private static bool IsGoogleHogpModel(RemoteModelType modelType) =>
        modelType is RemoteModelType.GoogleG9N9N or RemoteModelType.GoogleGY3LE or RemoteModelType.GoogleZTKAIR57;

    private static bool TryResolveKeyboardUsage(IRemoteDefinition definition, RemoteButton button, out byte usage)
    {
        if (TryGetKeyboardUsage(button, out usage))
            return true;
        return definition.NativeKeys.TryGetValue(button, out var policy) &&
               TryGetKeyboardUsageForVirtualKey(policy.VirtualKey, out usage);
    }

    private static void AddResolvedConsumerUsages(IRemoteDefinition definition, RemoteButton button, SortedSet<ushort> target)
    {
        if (TryGetConsumerUsage(button, out ushort usage))
        {
            target.Add(usage);
        }

        if (definition.NativeKeys.TryGetValue(button, out var policy) &&
            TryGetConsumerUsageForVirtualKey(policy.VirtualKey, out ushort nativeUsage))
        {
            target.Add(nativeUsage);
        }

        if (!IsGoogleHogpModel(definition.ModelType))
            return;

        switch (button)
        {
            case RemoteButton.Power:
                target.Add(0x019E);
                break;
            case RemoteButton.Up:
                target.Add(0x0042);
                break;
            case RemoteButton.Down:
                target.Add(0x0043);
                break;
            case RemoteButton.Left:
                target.Add(0x0044);
                break;
            case RemoteButton.Right:
                target.Add(0x0045);
                break;
            case RemoteButton.Ok:
                target.Add(0x0041);
                break;
            case RemoteButton.Voice:
            case RemoteButton.Menu:
                target.Add(ConsumerAcSearch);
                break;
            case RemoteButton.YouTube:
                target.Add(0x0077);
                break;
            case RemoteButton.Netflix:
                target.Add(0x0078);
                break;
            case RemoteButton.Input:
                target.Add(0x0089);
                target.Add(0x0189);
                break;
            case RemoteButton.Custom:
                target.Add(0x0079);
                target.Add(0x0089);
                target.Add(0x0189);
                target.Add(0x022A);
                break;
        }
    }

    /// <summary>
    /// Enumerates (keyboard usage, button) pairs emitted by a remote definition, including
    /// protocol-specific key codes such as Xiaomi's 0xF1 Back and 0x80/0x81 volume keys.
    /// </summary>
    private static IEnumerable<(byte Usage, RemoteButton Button)> EnumerateKeyboardUsages(IRemoteDefinition definition)
    {
        var seen = new HashSet<(byte, RemoteButton)>();
        foreach (var button in Enum.GetValues<RemoteButton>())
        {
            if (TryGetKeyboardUsage(button, out byte usage) && seen.Add((usage, button)))
                yield return (usage, button);
        }
        if (definition.ModelType is RemoteModelType.XiaomiRC001 or RemoteModelType.XiaomiRC003)
        {
            foreach (var (protocolUsage, protocolButton) in Core.Protocols.XiaomiProtocol.KeyboardUsages)
            {
                if (protocolUsage <= 0xFF && seen.Add(((byte)protocolUsage, protocolButton)))
                    yield return ((byte)protocolUsage, protocolButton);
            }
        }
    }

    /// <summary>
    /// Computes the set of keyboard HID usages to intercept inside WUDFHost.exe for a remote.
    /// Voice keyboard usages (e.g. Xiaomi F5) are always suppressed for the remote; all other
    /// buttons are suppressed iff any gesture or app-profile override has an active action
    /// (neither DirectPassthrough nor Disabled).
    /// </summary>
    public static byte[] ComputeSuppressedKeyboardUsages(
        IRemoteDefinition definition,
        IReadOnlyDictionary<RemoteButton, ButtonMapping>? mappings,
        IEnumerable<ApplicationButtonProfile>? applicationProfiles = null)
    {
        var result = new SortedSet<byte>();

        if (definition.NativeKeys.TryGetValue(RemoteButton.Voice, out var voicePolicy) &&
            TryGetKeyboardUsageForVirtualKey(voicePolicy.VirtualKey, out byte voiceUsage))
        {
            result.Add(voiceUsage);
        }

        foreach (var (usage, button) in EnumerateKeyboardUsages(definition))
        {
            if (mappings != null && mappings.TryGetValue(button, out var mapping) &&
                (ShouldSuppressAction(mapping.GetEffectiveAction(ButtonTrigger.SingleClick).Action) ||
                 ShouldSuppressAction(mapping.GetEffectiveAction(ButtonTrigger.DoubleClick).Action) ||
                 ShouldSuppressAction(mapping.GetEffectiveAction(ButtonTrigger.LongPress).Action)))
            {
                result.Add(usage);
                continue;
            }

            if (applicationProfiles == null) continue;
            foreach (var profile in applicationProfiles)
            {
                foreach (var ov in profile.Overrides ?? [])
                {
                    if (ov.Button != button) continue;
                    if (ShouldSuppressAction(ov.GetEffectiveAction(ButtonTrigger.SingleClick).Action) ||
                        ShouldSuppressAction(ov.GetEffectiveAction(ButtonTrigger.DoubleClick).Action) ||
                        ShouldSuppressAction(ov.GetEffectiveAction(ButtonTrigger.LongPress).Action))
                    {
                        result.Add(usage);
                        break;
                    }
                }
            }
        }

        return [.. result];
    }

    /// <summary>
    /// Computes the set of consumer HID usages to intercept inside WUDFHost.exe for a remote.
    /// Voice consumer usages (e.g. AC Search) are always suppressed for the remote; all other
    /// consumer buttons are suppressed iff any gesture or app-profile override has an active
    /// action (neither DirectPassthrough nor Disabled). When <paramref name="mappings"/> is null,
    /// all consumer usages declared in <see cref="IRemoteDefinition.NativeKeys"/> are suppressed.
    /// </summary>
    public static ushort[] ComputeSuppressedConsumerUsages(
        IRemoteDefinition definition,
        IReadOnlyDictionary<RemoteButton, ButtonMapping>? mappings = null,
        IEnumerable<ApplicationButtonProfile>? applicationProfiles = null)
    {
        var result = new SortedSet<ushort>();

        if (definition.NativeKeys.TryGetValue(RemoteButton.Voice, out var voicePolicy) &&
            TryGetConsumerUsageForVirtualKey(voicePolicy.VirtualKey, out ushort voiceUsage))
        {
            result.Add(voiceUsage);
        }
        else if (IsGoogleHogpModel(definition.ModelType))
        {
            result.Add(ConsumerAcSearch);
        }

        if (mappings == null)
        {
            foreach (var (button, _) in definition.NativeKeys)
            {
                AddResolvedConsumerUsages(definition, button, result);
            }
            return [.. result];
        }

        foreach (var (button, mapping) in mappings)
        {
            if (ShouldSuppressAction(mapping.GetEffectiveAction(ButtonTrigger.SingleClick).Action) ||
                ShouldSuppressAction(mapping.GetEffectiveAction(ButtonTrigger.DoubleClick).Action) ||
                ShouldSuppressAction(mapping.GetEffectiveAction(ButtonTrigger.LongPress).Action))
            {
                AddResolvedConsumerUsages(definition, button, result);
            }
        }

        if (applicationProfiles != null)
        {
            foreach (var profile in applicationProfiles)
            {
                foreach (var ov in profile.Overrides ?? [])
                {
                    if (ShouldSuppressAction(ov.GetEffectiveAction(ButtonTrigger.SingleClick).Action) ||
                        ShouldSuppressAction(ov.GetEffectiveAction(ButtonTrigger.DoubleClick).Action) ||
                        ShouldSuppressAction(ov.GetEffectiveAction(ButtonTrigger.LongPress).Action))
                    {
                        AddResolvedConsumerUsages(definition, ov.Button, result);
                    }
                }
            }
        }

        return [.. result];
    }
}
