// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

namespace RemoteBuddy.Core.Remotes;

// Values are the corresponding Windows virtual key codes.
public enum NativeKeyBehavior
{
    Apps = 0x5D,
    Refresh = 0x74,
    BrowserBack = 0xA6,
    BrowserSearch = 0xAA,
    BrowserHome = 0xAC,
    Mute = 0xAD,
    VolumeDown = 0xAE,
    VolumeUp = 0xAF,
    MediaPlayPause = 0xB3
}

/// <summary>
/// Declares the native Windows key/consumer behavior emitted by a physical remote button
/// so the per-device WUDFHost interception layer knows which HID usage to clear when
/// the button is owned by Remote Buddy.
/// </summary>
public readonly record struct NativeKeyPolicy(NativeKeyBehavior Behavior)
{
    public int VirtualKey => (int)Behavior;

    public static NativeKeyPolicy For(NativeKeyBehavior behavior) => new(behavior);
}
