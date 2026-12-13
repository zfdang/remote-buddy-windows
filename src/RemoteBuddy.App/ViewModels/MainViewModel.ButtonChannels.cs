// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Models;
using Channel = RemoteBuddy.Core.Models.OrdinaryButtonCaptureSource;

namespace RemoteBuddy.App.ViewModels;

public partial class MainViewModel
{
    private sealed class ButtonChannels
    {
        public Channel Observed;
        public Channel Down;
        public Channel Missed;
        public long FirstMiss;
        public long? LastWinner;
    }

    private readonly object _buttonChannelLock = new();
    private readonly Dictionary<(ulong Address, RemoteButton Button), ButtonChannels> _buttonChannels = [];

    private static Channel CaptureSource(InputSource source) => source switch
    {
        InputSource.HidReader => Channel.DirectHid,
        InputSource.RawInput => Channel.RawInput,
        InputSource.Gatt => Channel.Gatt,
        InputSource.Etw => Channel.Etw,
        _ => Channel.None
    };

    private static InputSource? Winner(Channel mask)
    {
        if ((mask & Channel.DirectHid) != 0) return InputSource.HidReader;
        if ((mask & Channel.RawInput) != 0) return InputSource.RawInput;
        if ((mask & Channel.Gatt) != 0) return InputSource.Gatt;
        if ((mask & Channel.Etw) != 0) return InputSource.Etw;
        return null;
    }

    private bool CanRestore(ulong address, Channel channel) => channel switch
    {
        Channel.DirectHid => _hidReaders.GetValueOrDefault(address)?.IsRunning == true,
        Channel.RawInput => RawInputRegistered && _bluetoothManager.IsDeviceReady(address),
        Channel.Gatt => _bluetoothManager.IsDeviceReady(address),
        Channel.Etw => IsEtwEffectivelyRunning,
        _ => false
    };

    private static bool MatchesHardware(ButtonChannelPreference saved, RemoteDevice device, RemoteDeviceInformation? info) =>
        saved.Model == device.ModelType &&
        (saved.Firmware == null || info?.FirmwareRevision == null || saved.Firmware == info.FirmwareRevision) &&
        (saved.ProductVersion == null || info?.ProductVersion == null || saved.ProductVersion == info.ProductVersion);

    private InputSource? ResolveButtonChannel(RemoteDevice device, RemoteButton button, InputSource source,
        bool isDown, bool held)
    {
        var winner = ResolveButtonChannelCore(device, button, source, isDown, held, out var learned);
        if (learned != null)
        {
            QueueChannelSave();
            AppLogger.Info($"Learned button channel addr=0x{device.BluetoothAddress:X12} button={button} preferred={learned.Source} firmware={learned.Firmware} hid={learned.ProductVersion:X4}", "Input");
        }
        return winner;
    }

    // Publish preferences atomically, then serialize on a worker outside the routing lock.
    // Coalesce updates during a save and drain outstanding writes on shutdown.
    private readonly object _channelSaveLock = new();
    private Task? _channelSave;
    private bool _channelSaveDirty;

    private void QueueChannelSave()
    {
        lock (_channelSaveLock)
        {
            _channelSaveDirty = true;
            _channelSave ??= Task.Run(() =>
            {
                while (true)
                {
                    lock (_channelSaveLock)
                    {
                        if (!_channelSaveDirty)
                        {
                            _channelSave = null;
                            return;
                        }
                        _channelSaveDirty = false;
                    }
                    _configService.Save();
                }
            });
        }
    }

    private void FlushChannelSave()
    {
        Task? pending;
        lock (_channelSaveLock) pending = _channelSave;
        pending?.GetAwaiter().GetResult();
    }

    private InputSource? ResolveButtonChannelCore(RemoteDevice device, RemoteButton button, InputSource source,
        bool isDown, bool held, out ButtonChannelPreference? learned)
    {
        learned = null;
        ulong address = device.BluetoothAddress;
        Channel channel = CaptureSource(source);
        bool learn = button is not (RemoteButton.None or RemoteButton.Voice) &&
            _configService.Current.Devices.Contains(device);
        lock (_buttonChannelLock)
        {
            if (!_buttonChannels.TryGetValue((address, button), out var state))
            {
                if (!isDown) return null;
                _buttonChannels[(address, button)] = state = new();
                if (learn && device.PreferredButtonChannels.GetValueOrDefault(button) is { } saved)
                {
                    if (MatchesHardware(saved, device, _bluetoothManager.GetDeviceInformation(address)) &&
                        CanRestore(address, saved.Source))
                        state.Observed = saved.Source;
                    AppLogger.Info($"Button channel addr=0x{address:X12} button={button} saved={saved.Source} restored={state.Observed} incoming={source}", "Input");
                }
            }

            if (isDown)
            {
                // Require a complete alternate press and a subsequent down on that
                // channel without any winner activity. Idle time alone never expires a preference.
                if (learn && !held && (state.Missed & channel) != 0 && GetTickCount64ForTest() - state.FirstMiss >= 1000)
                {
                    AppLogger.Info($"Button channel fallback addr=0x{address:X12} button={button} silent={Winner(state.Observed)} incoming={source}", "Input");
                    state.Observed = state.Down = state.Missed = Channel.None;
                }
                state.Observed |= channel;
                state.Down |= channel;
            }

            var winner = Winner(state.Observed);
            if (winner == source)
            {
                state.Missed = Channel.None;
                state.LastWinner = GetTickCount64ForTest();
            }
            if (isDown || (state.Down & channel) == 0) return winner;
            state.Down &= ~channel;
            if (winner != source)
            {
                // A delayed ETW echo is not evidence that the winner disappeared.
                if (state.LastWinner is long last && GetTickCount64ForTest() - last < 500) return winner;
                if (state.Missed == Channel.None) state.FirstMiss = GetTickCount64ForTest();
                state.Missed |= channel;
            }
            else if (learn)
            {
                // A stray up or a lone down must never change the persisted choice.
                var info = _bluetoothManager.GetDeviceInformation(address);
                var previous = device.PreferredButtonChannels.GetValueOrDefault(button);
                if (previous != null && !MatchesHardware(previous, device, info)) previous = null;
                var next = new ButtonChannelPreference(channel, device.ModelType,
                    info?.FirmwareRevision ?? previous?.Firmware, info?.ProductVersion ?? previous?.ProductVersion);
                if (next != previous)
                {
                    device.PreferredButtonChannels[button] = next;
                    learned = next;
                }
            }
            return winner;
        }
    }

    private void ClearObservedButtonSources(ulong? address = null, InputSource? source = null)
    {
        lock (_buttonChannelLock)
        {
            foreach (var key in _buttonChannels.Keys.Where(k => address == null || k.Address == address).ToArray())
            {
                if (source == null)
                {
                    _buttonChannels.Remove(key);
                    continue;
                }
                var state = _buttonChannels[key];
                state.Observed &= ~CaptureSource(source.Value);
                state.Down = state.Missed = Channel.None;
            }
        }
    }

    private static string DescribeButtonChannels(RemoteDevice? device) =>
        "preferredChannels=[" + string.Join(",", (device?.PreferredButtonChannels.ToArray() ?? [])
            .OrderBy(p => p.Key).Select(p => $"{p.Key}:{p.Value?.Source}")) + "]";
}
