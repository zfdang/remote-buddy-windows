// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Platform.Windows.Input;

[StructLayout(LayoutKind.Sequential)]
public struct INPUT
{
    public uint type;
    public InputUnion u;
}

[StructLayout(LayoutKind.Explicit)]
public struct InputUnion
{
    [FieldOffset(0)] public MOUSEINPUT mi;
    [FieldOffset(0)] public KEYBDINPUT ki;
    [FieldOffset(0)] public HARDWAREINPUT hi;
}

[StructLayout(LayoutKind.Sequential)]
public struct KEYBDINPUT
{
    public ushort wVk;
    public ushort wScan;
    public uint dwFlags;
    public uint time;
    public UIntPtr dwExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
public struct MOUSEINPUT
{
    public int dx;
    public int dy;
    public uint mouseData;
    public uint dwFlags;
    public uint time;
    public UIntPtr dwExtraInfo;
}

[StructLayout(LayoutKind.Sequential)]
public struct HARDWAREINPUT
{
    public uint uMsg;
    public ushort wParamL;
    public ushort wParamH;
}

public static class NativeInputSender
{
    public const uint INPUT_MOUSE = 0;
    public const uint INPUT_KEYBOARD = 1;
    public const uint MOUSEEVENTF_WHEEL = 0x0800;
    public const int WHEEL_DELTA = 120;
    public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const uint KEYEVENTF_UNICODE = 0x0004;

    // Virtual-Key codes
    public const ushort VK_LCONTROL = 0xA2;
    public const ushort VK_RCONTROL = 0xA3;
    public const ushort VK_LSHIFT = 0xA0;
    public const ushort VK_LMENU = 0xA4; // Alt
    public const ushort VK_RMENU = 0xA5;
    public const ushort VK_LWIN = 0x5B;
    public const ushort VK_RWIN = 0x5C;
    public const ushort VK_BACK = 0x08;
    public const ushort VK_TAB = 0x09;
    public const ushort VK_RETURN = 0x0D;
    public const ushort VK_ESCAPE = 0x1B;
    public const ushort VK_SPACE = 0x20;
    public const ushort VK_LEFT = 0x25;
    public const ushort VK_UP = 0x26;
    public const ushort VK_RIGHT = 0x27;
    public const ushort VK_DOWN = 0x28;
    public const ushort VK_PRIOR = 0x21; // Page Up
    public const ushort VK_NEXT = 0x22;  // Page Down
    public const ushort VK_END = 0x23;
    public const ushort VK_HOME = 0x24;
    public const ushort VK_INSERT = 0x2D;
    public const ushort VK_DELETE = 0x2E;
    public const ushort VK_APPS = 0x5D;
    public const ushort VK_F1 = 0x70;
    public const ushort VK_VOLUME_MUTE = 0xAD;
    public const ushort VK_VOLUME_DOWN = 0xAE;
    public const ushort VK_VOLUME_UP = 0xAF;
    public const ushort VK_MEDIA_NEXT_TRACK = 0xB0;
    public const ushort VK_MEDIA_PREV_TRACK = 0xB1;
    public const ushort VK_MEDIA_PLAY_PAUSE = 0xB3;

    public static readonly UIntPtr SyntheticEventMarker = new(0x56494201); // "VIB1"
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<ushort, byte> _heldSyntheticKeys = new();

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetSuspendState(
        [MarshalAs(UnmanagedType.Bool)] bool hibernate,
        [MarshalAs(UnmanagedType.Bool)] bool force,
        [MarshalAs(UnmanagedType.Bool)] bool disableWakeEvent);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowLongW(nint window, int index);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(nint window, int command);

    public static bool TryMinimizeForegroundWindow()
    {
        const int windowStyleIndex = -16;
        const int minimizeBox = 0x00020000;
        const int minimize = 6;
        nint window = GetForegroundWindow();
        return window != 0 && (GetWindowLongW(window, windowStyleIndex) & minimizeBox) != 0 &&
            window == GetForegroundWindow() && ShowWindowAsync(window, minimize);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    public static bool IsKeyPhysicallyDown(ushort vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    public static void TrackHeldKey(ushort vk) => _heldSyntheticKeys.TryAdd(vk, 0);

    public static void ReleaseAllHeldSyntheticKeys()
    {
        var keysToRelease = _heldSyntheticKeys.Keys.ToArray();
        if (keysToRelease.Length == 0) return;

        var inputs = keysToRelease.Select(k => CreateKeyInput(k, isKeyUp: true)).ToArray();
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        for (int i = 0; i < sent; i++) _heldSyntheticKeys.TryRemove(keysToRelease[i], out _);
    }

    public static bool IsExtendedKey(ushort vk) => vk switch
    {
        VK_LWIN or VK_RWIN or 0x5D /* VK_APPS */ => true,
        0xA6 or 0xAA or 0xAC => true, // Browser Back, Search, Home
        VK_RCONTROL or VK_RMENU => true,
        VK_LEFT or VK_UP or VK_RIGHT or VK_DOWN => true,
        0x21 /* VK_PRIOR/PageUp */ or 0x22 /* VK_NEXT/PageDown */ or 0x23 /* VK_END */ or 0x24 /* VK_HOME */ or 0x2D /* VK_INSERT */ or VK_DELETE => true,
        VK_VOLUME_MUTE or VK_VOLUME_DOWN or VK_VOLUME_UP or VK_MEDIA_NEXT_TRACK or VK_MEDIA_PREV_TRACK or VK_MEDIA_PLAY_PAUSE => true,
        _ => false
    };

    public static bool SendKey(ushort vk, bool isKeyUp)
    {
        var inputs = new INPUT[1];
        inputs[0] = CreateKeyInput(vk, isKeyUp);
        uint sent = SendInput(1, inputs, Marshal.SizeOf<INPUT>());
        if (sent == 1 && vk != 0)
        {
            if (isKeyUp) _heldSyntheticKeys.TryRemove(vk, out _);
            else TrackHeldKey(vk);
        }
        return sent == 1;
    }

    public static bool SendModifiedKey(ushort modifierVk, ushort keyVk)
    {
        var inputs = new INPUT[4];
        inputs[0] = CreateKeyInput(modifierVk, false);
        inputs[1] = CreateKeyInput(keyVk, false);
        inputs[2] = CreateKeyInput(keyVk, true);
        inputs[3] = CreateKeyInput(modifierVk, true);

        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent > 0 && sent < inputs.Length)
        {
            ReleasePartialSendInputs(inputs, sent);
        }
        return sent == inputs.Length;
    }

    internal static INPUT[] BuildUnclosedReleaseInputs(ReadOnlySpan<INPUT> inputs, uint sentCount)
    {
        int count = Math.Min((int)sentCount, inputs.Length);
        if (count <= 0) return [];

        var openKeys = new List<(ushort Vk, ushort Scan, bool IsUnicode)>(count);
        for (int i = 0; i < count; i++)
        {
            if (inputs[i].type != INPUT_KEYBOARD) continue;
            var ki = inputs[i].u.ki;
            bool isUnicode = (ki.dwFlags & KEYEVENTF_UNICODE) != 0;
            if (!isUnicode && ki.wVk == 0) continue;

            bool isUp = (ki.dwFlags & KEYEVENTF_KEYUP) != 0;
            var entry = (ki.wVk, isUnicode ? ki.wScan : (ushort)0, isUnicode);
            if (!isUp)
            {
                openKeys.Add(entry);
            }
            else
            {
                for (int j = openKeys.Count - 1; j >= 0; j--)
                {
                    if (openKeys[j] == entry)
                    {
                        openKeys.RemoveAt(j);
                        break;
                    }
                }
            }
        }

        if (openKeys.Count == 0) return [];
        var releases = new INPUT[openKeys.Count];
        for (int i = 0; i < openKeys.Count; i++)
        {
            var entry = openKeys[openKeys.Count - 1 - i];
            releases[i] = entry.IsUnicode
                ? new INPUT
                {
                    type = INPUT_KEYBOARD,
                    u = new InputUnion
                    {
                        ki = new KEYBDINPUT
                        {
                            wScan = entry.Scan,
                            dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP,
                            dwExtraInfo = SyntheticEventMarker
                        }
                    }
                }
                : CreateKeyInput(entry.Vk, isKeyUp: true);
        }
        return releases;
    }

    private static void ReleasePartialSendInputs(ReadOnlySpan<INPUT> inputs, uint sentCount)
    {
        var releases = BuildUnclosedReleaseInputs(inputs, sentCount);
        if (releases.Length == 0) return;

        uint relSent = SendInput((uint)releases.Length, releases, Marshal.SizeOf<INPUT>());
        for (int i = (int)relSent; i < releases.Length; i++)
        {
            if (releases[i].u.ki.wVk != 0)
            {
                TrackHeldKey(releases[i].u.ki.wVk);
            }
        }
    }

    public static bool TryParseShortcut(string shortcut, out List<ushort> modifiers, out ushort mainKey) =>
        ShortcutKeyParser.TryParse(shortcut, out modifiers, out mainKey);

    public static bool AreShortcutsEquivalent(string? first, string? second) =>
        ShortcutKeyParser.AreEquivalent(first, second);

    public static bool SendShortcutDown(string shortcut)
    {
        if (!TryParseShortcut(shortcut, out var modifiers, out ushort mainKey)) return false;
        var inputs = new List<INPUT>();
        foreach (var mod in modifiers) inputs.Add(CreateKeyInput(mod, false));
        if (mainKey != 0)
        {
            inputs.Add(CreateKeyInput(mainKey, false));
        }
        var inputArray = inputs.ToArray();
        uint sent = SendInput((uint)inputArray.Length, inputArray, Marshal.SizeOf<INPUT>());
        if (sent == inputArray.Length)
        {
            for (int i = 0; i < sent; i++) TrackHeldKey(inputArray[i].u.ki.wVk);
            return true;
        }
        if (sent > 0)
        {
            ReleasePartialSendInputs(inputArray, sent);
        }
        return false;
    }

    public static INPUT[] CreateShortcutReleaseInputs(string shortcut)
    {
        if (!TryParseShortcut(shortcut, out var modifiers, out ushort mainKey)) return [];
        var inputs = new List<INPUT>();
        if (mainKey != 0) inputs.Add(CreateKeyInput(mainKey, true));
        for (int i = modifiers.Count - 1; i >= 0; i--)
            inputs.Add(CreateKeyInput(modifiers[i], true));
        return inputs.ToArray();
    }

    public static bool SendShortcutUp(string shortcut)
    {
        // GetAsyncKeyState includes injected keys, so it cannot establish that
        // a modifier is physically held. Balance every key we pressed.
        var inputs = CreateShortcutReleaseInputs(shortcut);
        if (inputs.Length == 0) return false;
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        for (int i = 0; i < sent; i++) _heldSyntheticKeys.TryRemove(inputs[i].u.ki.wVk, out _);
        return sent == inputs.Length;
    }

    public static bool SendShortcutClick(string shortcut)
    {
        if (!TryParseShortcut(shortcut, out var modifiers, out ushort mainKey)) return false;

        // Only press and release modifiers that are not already physically held by the user (excluding keys we synthetically hold)
        var ownedModifiers = modifiers.Where(m => !(IsKeyPhysicallyDown(m) && !_heldSyntheticKeys.ContainsKey(m))).ToList();

        var inputs = new List<INPUT>();
        foreach (var mod in ownedModifiers) inputs.Add(CreateKeyInput(mod, false));
        if (mainKey != 0)
        {
            inputs.Add(CreateKeyInput(mainKey, false));
            inputs.Add(CreateKeyInput(mainKey, true));
        }
        for (int i = ownedModifiers.Count - 1; i >= 0; i--) inputs.Add(CreateKeyInput(ownedModifiers[i], true));

        var inputArray = inputs.ToArray();
        uint sent = SendInput((uint)inputArray.Length, inputArray, Marshal.SizeOf<INPUT>());
        if (sent > 0 && sent < inputArray.Length)
        {
            ReleasePartialSendInputs(inputArray, sent);
        }
        return sent == inputArray.Length;
    }

    public static bool SendShortcutString(string shortcut) => SendShortcutClick(shortcut);

    public static bool SendMedia(MediaCommand command)
    {
        ushort vk = command switch
        {
            MediaCommand.PlayPause => VK_MEDIA_PLAY_PAUSE,
            MediaCommand.VolumeUp => VK_VOLUME_UP,
            MediaCommand.VolumeDown => VK_VOLUME_DOWN,
            MediaCommand.Mute => VK_VOLUME_MUTE,
            MediaCommand.NextTrack => VK_MEDIA_NEXT_TRACK,
            MediaCommand.PreviousTrack => VK_MEDIA_PREV_TRACK,
            _ => 0
        };

        return SendKeyClick(vk);
    }

    internal static bool SendKeyClick(ushort vk)
    {
        if (vk == 0) return false;
        var inputs = new[] { CreateKeyInput(vk, false), CreateKeyInput(vk, true) };
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent > 0 && sent < inputs.Length)
        {
            ReleasePartialSendInputs(inputs, sent);
        }
        return sent == inputs.Length;
    }

    public static bool SendUnicodeText(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;

        string normalized = text.Replace("\r\n", "\r").Replace("\n", "\r");
        var inputs = new List<INPUT>();
        foreach (char c in normalized)
        {
            if (c == '\r')
            {
                inputs.Add(CreateKeyInput(VK_RETURN, false));
                inputs.Add(CreateKeyInput(VK_RETURN, true));
                continue;
            }

            inputs.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new InputUnion
                {
                    ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE, dwExtraInfo = SyntheticEventMarker }
                }
            });
            inputs.Add(new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new InputUnion
                {
                    ki = new KEYBDINPUT { wScan = c, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP, dwExtraInfo = SyntheticEventMarker }
                }
            });
        }

        var inputArray = inputs.ToArray();
        uint sent = SendInput((uint)inputArray.Length, inputArray, Marshal.SizeOf<INPUT>());
        if (sent > 0 && sent < inputArray.Length)
        {
            ReleasePartialSendInputs(inputArray, sent);
        }
        return sent == inputArray.Length;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowRect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out WindowRect bounds);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int MapWindowPoints(nint from, nint to, ref System.Drawing.Point point, uint count);

    [DllImport("user32.dll")]
    private static extern nint ChildWindowFromPointEx(nint parent, System.Drawing.Point point, uint flags);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(nint window, uint message, nuint wParam, nint lParam);

    internal static (nuint Delta, nint Position) WheelMessage(int lines, System.Drawing.Point point, bool shift, bool control)
    {
        // WM_MOUSEWHEEL packs a signed delta and signed screen coordinates into 16-bit words.
        uint delta = unchecked((uint)(lines * WHEEL_DELTA << 16));
        int coordinates = (point.Y << 16) | (point.X & 0xffff);
        const uint mkShift = 0x0004, mkControl = 0x0008;
        return (delta | (shift ? mkShift : 0) | (control ? mkControl : 0), coordinates);
    }

    private static nint ChildAtScreenPoint(nint parent, System.Drawing.Point screenPoint)
    {
        const uint skipInvisible = 1, skipDisabled = 2, skipTransparent = 4;
        // Map one screen point into each parent's client space, including mirrored layouts.
        // A zero offset is valid. The runtime clears last error before this P/Invoke.
        if (MapWindowPoints(0, parent, ref screenPoint, 1) == 0 && Marshal.GetLastPInvokeError() != 0)
            return 0;
        return ChildWindowFromPointEx(parent, screenPoint, skipInvisible | skipDisabled | skipTransparent);
    }

    internal static nint WheelTarget(nint window, System.Drawing.Point center,
        Func<nint, System.Drawing.Point, nint> childAtPoint)
    {
        // Walk only the foreground subtree. A topmost overlay is never a candidate.
        var current = window;
        for (int depth = 0; depth < 32; depth++)
        {
            var child = childAtPoint(current, center);
            if (child == 0 || child == current) break;
            current = child;
        }
        return current;
    }

    internal static bool PostWindowWheel(int lines, Func<nint> foregroundWindow)
    {
        const uint root = 2, mouseWheel = 0x020A;
        var window = foregroundWindow();
        if (window == 0 || !GetWindowRect(window, out var rect) ||
            rect.Right <= rect.Left || rect.Bottom <= rect.Top) return false;
        // Target the child under the center, without moving the physical pointer.
        var center = new System.Drawing.Point((rect.Left + rect.Right) / 2, (rect.Top + rect.Bottom) / 2);
        var target = WheelTarget(window, center, ChildAtScreenPoint);
        const ushort vkShift = 0x10, vkControl = 0x11;
        var (delta, coordinates) = WheelMessage(lines, center,
            IsKeyPhysicallyDown(vkShift), IsKeyPhysicallyDown(vkControl));
        return window == foregroundWindow() && GetAncestor(target, root) == window &&
            PostMessageW(target, mouseWheel, delta, coordinates);
    }

    public static bool SendMouseWheel(int lines, bool atPointer)
    {
        if (lines == 0) return false;
        if (!atPointer) return PostWindowWheel(lines, GetForegroundWindow);

        var inputs = new[]
        {
            new INPUT
            {
                type = INPUT_MOUSE,
                u = new InputUnion
                {
                    mi = new MOUSEINPUT
                    {
                        mouseData = unchecked((uint)(lines * WHEEL_DELTA)),
                        dwFlags = MOUSEEVENTF_WHEEL,
                        dwExtraInfo = SyntheticEventMarker
                    }
                }
            }
        };
        return SendInput(1, inputs, Marshal.SizeOf<INPUT>()) == 1;
    }

    public static bool SendDeleteLine()
    {
        var inputs = new[]
        {
            CreateKeyInput(VK_LSHIFT, false),
            CreateKeyInput(VK_HOME, false),
            CreateKeyInput(VK_HOME, true),
            CreateKeyInput(VK_LSHIFT, true),
            CreateKeyInput(VK_BACK, false),
            CreateKeyInput(VK_BACK, true)
        };
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (sent > 0 && sent < inputs.Length)
        {
            ReleasePartialSendInputs(inputs, sent);
        }
        return sent == inputs.Length;
    }

    public static bool TryLockWorkStation()
    {
        try
        {
            return LockWorkStation();
        }
        catch
        {
            return false;
        }
    }

    // Requests system sleep (S3/Modern Standby) via SetSuspendState for remotes whose
    // System Control report was zeroed by the WUDFHost hook. Note: SetSuspendState does
    // not query Windows' configured power-button policy; force=false lets apps respond cleanly.
    public static bool TryRequestSystemPower()
    {
        try
        {
            return SetSuspendState(hibernate: false, force: false, disableWakeEvent: false);
        }
        catch
        {
            return false;
        }
    }

    public static bool TryGetDirectionVirtualKey(RemoteButton button, out ushort vk)
    {
        vk = button switch
        {
            RemoteButton.Up => VK_UP,
            RemoteButton.Down => VK_DOWN,
            RemoteButton.Left => VK_LEFT,
            RemoteButton.Right => VK_RIGHT,
            _ => 0
        };
        return vk != 0;
    }

    public static INPUT CreateKeyInput(ushort vk, bool isKeyUp)
    {
        uint flags = isKeyUp ? KEYEVENTF_KEYUP : 0;
        if (IsExtendedKey(vk))
        {
            flags |= KEYEVENTF_EXTENDEDKEY;
        }

        return new()
        {
            type = INPUT_KEYBOARD,
            u = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    wScan = (ushort)MapVirtualKeyW(vk, 0),
                    dwFlags = flags,
                    dwExtraInfo = SyntheticEventMarker
                }
            }
        };
    }
}
