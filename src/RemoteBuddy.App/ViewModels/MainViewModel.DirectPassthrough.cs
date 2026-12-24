// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.ViewModels;

public partial class MainViewModel
{
    private const int DirectPassthroughInitialRepeatMs = 500;
    private const int DirectPassthroughRepeatIntervalMs = 83;

    private readonly Dictionary<(ulong Address, RemoteButton Button), DirectPassthroughHold> _directPassthroughHeld = [];

    private sealed class DirectPassthroughHold(byte usage, ushort virtualKey)
    {
        private readonly object _sync = new();
        private Timer? _repeatTimer;
        private bool _stopped;

        public byte Usage { get; } = usage;
        public ushort VirtualKey { get; } = virtualKey;

        public void StartRepeat(Func<ushort, bool, bool> sendKey, int initialDelayMs, int intervalMs)
        {
            lock (_sync)
            {
                if (_stopped) return;
                _repeatTimer = new Timer(_ => TrySendRepeat(sendKey), null, initialDelayMs, intervalMs);
            }
        }

        private void TrySendRepeat(Func<ushort, bool, bool> sendKey)
        {
            lock (_sync)
            {
                if (_stopped) return;
                sendKey(VirtualKey, false);
            }
        }

        public void Stop(Func<ushort, bool, bool> sendKey)
        {
            Timer? timer;
            lock (_sync)
            {
                if (_stopped) return;
                _stopped = true;
                timer = _repeatTimer;
                _repeatTimer = null;
                sendKey(VirtualKey, true);
            }
            timer?.Dispose();
        }
    }

    /// <summary>
    /// The Hook always swallows reports from configured remotes and forwards the original bytes
    /// to the app. For buttons configured as DirectPassthrough (direction keys + OK only), the app
    /// emits the configured key code as native KeyDown/KeyUp with hold-repeat instead of running
    /// any mapped action — mirroring the macOS implementation.
    /// </summary>
    private bool TryHandleDirectPassthrough(ulong address, RemoteButton button, bool isDown, RemoteDevice device)
    {
        if (!isDown)
            return StopDirectPassthrough(address, button);

        if (!ButtonActionCatalog.SupportsDirectPassthrough(button, device.ModelType)) return false;

        var foreground = device.ApplicationButtonProfiles.Count != 0 ? CaptureForegroundApplicationForTest() : null;
        var action = device.ResolveButtonMapping(button, foreground?.ExecutablePath, foreground?.PackageFamilyName, out _)
            ?.GetEffectiveAction(ButtonTrigger.SingleClick);
        if (action is not { Action: ButtonAction.DirectPassthrough }) return false;

        byte usage = ButtonActionCatalog.ResolveDirectPassthroughKeyUsage(button, action);
        StartDirectPassthrough(address, button, usage);
        return true;
    }

    private void StartDirectPassthrough(ulong address, RemoteButton button, byte keyboardUsage)
    {
        ushort vk = MapHidKeyboardUsageToVirtualKey(keyboardUsage);
        if (vk == 0) return;

        // Windows tracks the output key globally. Share its timer until the last
        // physical owner releases it, even when the owners are different remotes.
        var owner = (address, button);
        if (_directPassthroughHeld.TryGetValue(owner, out var previous))
        {
            if (previous.VirtualKey == vk) return;
            StopDirectPassthrough(address, button);
        }
        var existing = _directPassthroughHeld.Values.FirstOrDefault(h => h.VirtualKey == vk);
        if (existing != null)
        {
            _directPassthroughHeld[owner] = existing;
            return;
        }

        var hold = new DirectPassthroughHold(keyboardUsage, vk);
        _directPassthroughHeld[(address, button)] = hold;
        SendDirectPassthroughKeyForTest(vk, false);
        hold.StartRepeat(SendDirectPassthroughKeyForTest, DirectPassthroughInitialRepeatMs, DirectPassthroughRepeatIntervalMs);
        AppLogger.Info($"Direct passthrough key down: addr=0x{address:X12}, button={button}, hidUsage=0x{keyboardUsage:X2}, vk=0x{vk:X2}", "MainViewModel");
    }

    private bool StopDirectPassthrough(ulong address, RemoteButton button)
    {
        if (!_directPassthroughHeld.Remove((address, button), out var hold)) return false;
        if (_directPassthroughHeld.ContainsValue(hold)) return true;
        hold.Stop(SendDirectPassthroughKeyForTest);
        AppLogger.Info($"Direct passthrough key up: addr=0x{address:X12}, button={button}, hidUsage=0x{hold.Usage:X2}, vk=0x{hold.VirtualKey:X2}", "MainViewModel");
        return true;
    }

    private void StopDirectPassthroughForDevice(ulong address)
    {
        foreach (var key in _directPassthroughHeld.Keys.Where(k => k.Address == address).ToArray())
        {
            StopDirectPassthrough(key.Address, key.Button);
        }
    }

    private void StopAllDirectPassthrough()
    {
        foreach (var key in _directPassthroughHeld.Keys.ToArray())
        {
            StopDirectPassthrough(key.Address, key.Button);
        }
    }

    private static ushort MapHidKeyboardUsageToVirtualKey(byte usage) => usage switch
    {
        0x2C => NativeInputSender.VK_SPACE,
        0x28 => NativeInputSender.VK_RETURN,
        0x29 => NativeInputSender.VK_ESCAPE,
        0x2A => NativeInputSender.VK_BACK,
        0x2B => NativeInputSender.VK_TAB,
        0x52 => NativeInputSender.VK_UP,
        0x51 => NativeInputSender.VK_DOWN,
        0x50 => NativeInputSender.VK_LEFT,
        0x4F => NativeInputSender.VK_RIGHT,
        0x4B => NativeInputSender.VK_PRIOR,
        0x4E => NativeInputSender.VK_NEXT,
        _ => 0
    };
}
