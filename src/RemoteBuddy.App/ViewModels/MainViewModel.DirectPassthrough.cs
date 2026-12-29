// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.ViewModels;

public partial class MainViewModel
{
    private const int DirectPassthroughInitialRepeatMs = 500;
    private const int DirectPassthroughRepeatIntervalMs = 83;
    private const int DirectPassthroughMaxHoldMs = 60_000;

    internal int DirectPassthroughInitialRepeatMsForTest { get; set; } = DirectPassthroughInitialRepeatMs;
    internal int DirectPassthroughRepeatIntervalMsForTest { get; set; } = DirectPassthroughRepeatIntervalMs;
    internal int DirectPassthroughMaxHoldMsForTest { get; set; } = DirectPassthroughMaxHoldMs;

    private readonly Dictionary<(ulong Address, RemoteButton Button), DirectPassthroughHold> _directPassthroughHeld = [];

    private sealed class DirectPassthroughHold(
        byte usage,
        ushort virtualKey,
        long startedAtMs,
        int maxHoldMs,
        Func<long> getTickCount64,
        Func<bool> canContinue,
        Action<DirectPassthroughHold, string> onAutoStop)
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
            Timer? timerToDispose = null;
            string? stopReason = null;
            lock (_sync)
            {
                if (_stopped) return;
                long elapsedMs = getTickCount64() - startedAtMs;
                if (elapsedMs >= maxHoldMs)
                {
                    stopReason = $"watchdog_timeout_{elapsedMs}ms";
                }
                else if (!canContinue())
                {
                    stopReason = "context_guard";
                }

                if (stopReason != null)
                {
                    _stopped = true;
                    timerToDispose = _repeatTimer;
                    _repeatTimer = null;
                    sendKey(VirtualKey, true);
                }
                else
                {
                    sendKey(VirtualKey, false);
                }
            }

            if (stopReason != null)
            {
                timerToDispose?.Dispose();
                onAutoStop(this, stopReason);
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
    /// The Hook swallows reports from configured remotes and forwards the original bytes
    /// to the app. For buttons configured as DirectPassthrough (direction keys + OK only), the app
    /// emits the configured key code as native KeyDown/KeyUp with hold-repeat instead of running
    /// any mapped action — mirroring the macOS implementation.
    /// </summary>
    private bool CanUseDirectPassthrough(ulong address, RemoteModelType model, InputSource source) =>
        source is InputSource.WudfTap or InputSource.Direct ||
        (!IsWudfTapActive(address) &&
         model is RemoteModelType.GoogleG9N9N or RemoteModelType.GoogleGY3LE or RemoteModelType.GoogleZTKAIR57);

    private bool TryHandleDirectPassthrough(
        ulong address,
        RemoteButton button,
        bool isDown,
        RemoteDevice device,
        ButtonMapping? resolvedMapping = null,
        ForegroundApplication? foreground = null,
        bool usesApplicationOverride = false)
    {
        if (!isDown)
            return StopDirectPassthrough(address, button);

        if (!ButtonActionCatalog.SupportsDirectPassthrough(button, device.ModelType)) return false;

        if (resolvedMapping == null)
        {
            if (device.ApplicationButtonProfiles.Count != 0)
                foreground = CaptureForegroundApplicationForTest();
            resolvedMapping = device.ResolveButtonMapping(
                button,
                foreground?.ExecutablePath,
                foreground?.PackageFamilyName,
                out usesApplicationOverride);
        }

        var action = resolvedMapping?.GetEffectiveAction(ButtonTrigger.SingleClick);
        if (action is not { Action: ButtonAction.DirectPassthrough }) return false;

        byte usage = ButtonActionCatalog.ResolveDirectPassthroughKeyUsage(button, action);
        bool hasAppProfiles = device.ApplicationButtonProfiles.Count != 0;
        StartDirectPassthrough(
            address,
            button,
            usage,
            canContinue: () => CanContinueDirectPassthrough(device, button, usage, hasAppProfiles, foreground, usesApplicationOverride));
        return true;
    }

    private bool CanContinueDirectPassthrough(
        RemoteDevice device,
        RemoteButton button,
        byte expectedUsage,
        bool hasAppProfiles,
        ForegroundApplication? initialForeground,
        bool usesApplicationOverride)
    {
        if (_disposed || _isCommonPhraseOverlayOpen || IsMappingPreviewSuppressed())
            return false;

        if (!hasAppProfiles)
            return true;

        var current = CaptureForegroundApplicationForTest();
        if (usesApplicationOverride && initialForeground is { } target)
        {
            bool stillSameApp = current is { } fg &&
                (fg.ProcessId == target.ProcessId ||
                 (target.PackageFamilyName is not null &&
                  string.Equals(target.PackageFamilyName, fg.PackageFamilyName, StringComparison.OrdinalIgnoreCase)) ||
                 (target.ExecutablePath is not null &&
                  string.Equals(target.ExecutablePath, fg.ExecutablePath, StringComparison.OrdinalIgnoreCase)));
            if (!stillSameApp)
                return false;
        }

        var nowAction = device.ResolveButtonMapping(button, current?.ExecutablePath, current?.PackageFamilyName, out _)
            ?.GetEffectiveAction(ButtonTrigger.SingleClick);
        return nowAction is { Action: ButtonAction.DirectPassthrough } &&
               ButtonActionCatalog.ResolveDirectPassthroughKeyUsage(button, nowAction) == expectedUsage;
    }

    private void StartDirectPassthrough(ulong address, RemoteButton button, byte keyboardUsage, Func<bool> canContinue)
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

        var hold = new DirectPassthroughHold(
            keyboardUsage,
            vk,
            GetTickCount64ForTest(),
            DirectPassthroughMaxHoldMsForTest,
            GetTickCount64ForTest,
            canContinue,
            OnDirectPassthroughAutoStopped);
        _directPassthroughHeld[owner] = hold;
        SendDirectPassthroughKeyUnified(vk, false);
        hold.StartRepeat(
            SendDirectPassthroughKeyUnified,
            DirectPassthroughInitialRepeatMsForTest,
            DirectPassthroughRepeatIntervalMsForTest);
        AppLogger.Info($"Direct passthrough key down: addr=0x{address:X12}, button={button}, hidUsage=0x{keyboardUsage:X2}, vk=0x{vk:X2}", "MainViewModel");
    }

    private void OnDirectPassthroughAutoStopped(DirectPassthroughHold hold, string reason)
    {
        AppLogger.Warn($"Direct passthrough auto-stopped: reason={reason}, hidUsage=0x{hold.Usage:X2}, vk=0x{hold.VirtualKey:X2}", "MainViewModel");
        RunOnUi(() =>
        {
            foreach (var key in _directPassthroughHeld.Where(pair => ReferenceEquals(pair.Value, hold)).Select(pair => pair.Key).ToArray())
            {
                _directPassthroughHeld.Remove(key);
            }
        });
    }

    private bool SendDirectPassthroughKeyUnified(ushort vk, bool isKeyUp)
    {
        if (IsAdministratorForTest() &&
            UsbIpKeyboard.TryEncodeVirtualKey(vk, out _, out _))
        {
            if (_usbKeyboardDriver.ReadyKeyboard is { } keyboard)
            {
                _usbIpKeyboardIoGate.Wait();
                try
                {
                    return keyboard.SendKey(vk, isKeyUp);
                }
                finally
                {
                    _usbIpKeyboardIoGate.Release();
                }
            }
            if (!isKeyUp && _usbKeyboardDriver.CanAttemptActivation)
            {
                _ = _usbKeyboardDriver.ActivateAsync();
            }
        }
        return SendDirectPassthroughKeyForTest(vk, isKeyUp);
    }

    private bool StopDirectPassthrough(ulong address, RemoteButton button)
    {
        if (!_directPassthroughHeld.Remove((address, button), out var hold)) return false;
        if (_directPassthroughHeld.ContainsValue(hold)) return true;
        hold.Stop(SendDirectPassthroughKeyUnified);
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
