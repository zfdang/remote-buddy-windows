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

public enum NativeKeyCondition { RemotePress, MappingPresent, VoiceWindow }
public enum NativeKeyMethod { MatchRemoteReport, DeferF5, DirectSuppress }

public readonly record struct NativeKeyPolicy(
    NativeKeyBehavior Behavior, NativeKeyCondition Condition, NativeKeyMethod Method)
{
    public int VirtualKey => (int)Behavior;
    public static NativeKeyPolicy OnPress(NativeKeyBehavior behavior) =>
        new(behavior, NativeKeyCondition.RemotePress, NativeKeyMethod.MatchRemoteReport);

    // An explicit Disabled mapping also owns the button. Default media actions
    // go through the same dispatcher as custom mappings, exactly once.
    public static NativeKeyPolicy Mapped(NativeKeyBehavior behavior) =>
        new(behavior, NativeKeyCondition.MappingPresent, NativeKeyMethod.MatchRemoteReport);

    // For native HID keyboard keys whose Raw Input edge is suppressed together
    // with the OS keystroke by WH_KEYBOARD_LL: no remote report can arrive to
    // match against, so the hook owns both suppression and button dispatch.
    public static NativeKeyPolicy SuppressDirect(NativeKeyBehavior behavior) =>
        new(behavior, NativeKeyCondition.RemotePress, NativeKeyMethod.DirectSuppress);

    public static NativeKeyPolicy VoiceF5 =>
        new(NativeKeyBehavior.Refresh, NativeKeyCondition.VoiceWindow, NativeKeyMethod.DeferF5);
}
