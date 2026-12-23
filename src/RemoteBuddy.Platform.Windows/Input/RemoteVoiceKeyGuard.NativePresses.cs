// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

namespace RemoteBuddy.Platform.Windows.Input;

public sealed partial class RemoteVoiceKeyGuard
{
    // Hook callbacks, remote reports and timer callbacks are serialized on the
    // installer's UI thread. Never wait for Raw Input inside WH_KEYBOARD_LL.
    internal const int MatchWindowMs = 120;
    internal Func<ushort, bool> ReplayNativeClick { get; set; } = NativeInputSender.SendKeyClick;
    private readonly Dictionary<int, (long Tick, ulong Address)> _reports = [];
    private readonly List<NativePress> _waiting = [];
    private (ulong Address, long Tick) _lastSearchReport;

    // Native HID keyboard keys whose Raw Input edge disappears once WH_KEYBOARD_LL
    // blocks the OS keystroke. Suppress them directly and report the press/release
    // to the app instead of waiting for an unreachable remote report match.
    private int[] _directlySuppressedVirtualKeys = [];
    // Owned exclusively by the WH_KEYBOARD_LL hook thread (never locked in OnKeyboard).
    private readonly HashSet<int> _activeDirectSuppressedVirtualKeys = [];
    public Action<int, bool>? DirectNativeKeyEvent { get; set; }

    public IReadOnlyCollection<int> DirectlySuppressedVirtualKeys =>
        Volatile.Read(ref _directlySuppressedVirtualKeys);

    public void SetDirectlySuppressedVirtualKeys(IEnumerable<int>? virtualKeys)
    {
        var sorted = (virtualKeys ?? [])
            .Where(vk => vk > 0 && vk != F5Key)
            .Distinct()
            .OrderBy(static vk => vk)
            .ToArray();
        Volatile.Write(ref _directlySuppressedVirtualKeys, sorted);
    }

    internal bool TrySuppressDirectNativeKey(int vk, long message, uint flags, nuint extra, out bool isDown, out bool handled)
    {
        isDown = false;
        bool configured = Volatile.Read(ref _directlySuppressedVirtualKeys).Contains(vk);
        bool active = _activeDirectSuppressedVirtualKeys.Contains(vk);
        handled = configured || active;
        if (!handled) return false;
        if (message is not (0x100 or 0x104 or 0x101 or 0x105)) return false;
        if (extra == NativeInputSender.SyntheticEventMarker) return false;
        if ((flags & InjectedKeyFlag) != 0) return false;

        if (message is 0x101 or 0x105)
        {
            if (!_activeDirectSuppressedVirtualKeys.Remove(vk)) return false;
            DirectNativeKeyEvent?.Invoke(vk, false);
            LogOffThread($"Direct native key blocked: action=Blocked vk=0x{vk:X2} isDown=False flags=0x{flags:X2}");
            return true;
        }

        if (!configured) return false;
        // Leave Alt/Ctrl/Shift/Win-modified PC keyboard shortcuts alone while ignoring
        // Remote Buddy's own held voice-shortcut modifiers.
        if (!active && ((flags & 0x20u) != 0 || IsAnyModifierDown(GetTickCount64ForTest(), voiceSessionActive())))
            return false;

        _activeDirectSuppressedVirtualKeys.Add(vk);
        isDown = true;
        DirectNativeKeyEvent?.Invoke(vk, true);
        LogOffThread($"Direct native key blocked: action=Blocked vk=0x{vk:X2} isDown=True flags=0x{flags:X2}");
        return true;
    }

    private sealed class NativePress(int vk, long tick)
    {
        public readonly int Vk = vk;
        public readonly long Tick = tick;
        public Action? Cancel;
        public int Count = 1;
        public bool Replayed;
    }

    public void ObserveRemotePress(int vk, ulong address)
    {
        if (address == 0 || !Volatile.Read(ref _suppressedVirtualKeys).Contains(vk)) return;
        ApplyNativeReset();
        long now = GetTickCount64ForTest();
        // Raw Input, direct HID and ATVV can all report the same T1 press.
        // Do not leave a second match for an unrelated keyboard Search key.
        if (vk == BrowserSearchKey)
        {
            if (_lastSearchReport.Address == address && now - _lastSearchReport.Tick <= MatchWindowMs) return;
            _lastSearchReport = (address, now);
        }
        var pending = _waiting.FindLast(p => p.Vk == vk && now - p.Tick <= MatchWindowMs);
        if (pending != null)
        {
            _waiting.Remove(pending);
            pending.Cancel?.Invoke();
            LogMatch(vk, address, now - pending.Tick);
            return;
        }
        _reports[vk] = (now, address);
    }

    private static void LogMatch(int vk, ulong address, long delta) =>
        LogOffThread($"Native key matched: action=Blocked vk=0x{vk:X2} addr=0x{address:X12} reportMinusHookMs={delta}");

    internal bool SuppressStickyVirtualKey((int Vk, bool Consumer) key, long message, bool enabled)
    {
        if (message is 0x101 or 0x105) return _stickySuppressedVirtualKeys.Remove(key);
        if (message is not (0x100 or 0x104)) return false;
        if (_stickySuppressedVirtualKeys.TryGetValue(key, out var held))
        {
            if (held.Replayed)
            {
                // The unmatched click already completed. Let hardware repeats
                // and their final physical release through together.
                _stickySuppressedVirtualKeys.Remove(key);
                return false;
            }
            held.Count++;
            return true;
        }
        if (!enabled) return false;
        long now = GetTickCount64ForTest();
        var press = new NativePress(key.Vk, now);
        _stickySuppressedVirtualKeys[key] = press;
        if (_reports.Remove(key.Vk, out var report) && now - report.Tick <= MatchWindowMs)
        {
            LogMatch(key.Vk, report.Address, report.Tick - now);
            return true;
        }

        // The system VK may precede the report. Defer only candidate keys,
        // then return unmatched keyboard clicks with our own marker.
        if (ScheduleNative == null)
        {
            _stickySuppressedVirtualKeys.Remove(key);
            return false;
        }
        int generation = _appliedNativeGeneration;
        _waiting.Add(press);
        press.Cancel = ScheduleNative(MatchWindowMs, () =>
        {
            ApplyNativeReset();
            if (generation != _appliedNativeGeneration || !_waiting.Remove(press)) return;
            if (!Volatile.Read(ref _suppressedVirtualKeys).Contains(key.Vk)) return;
            press.Replayed = true;
            bool sent = true;
            for (int i = 0; i < press.Count; i++)
            {
                if (generation != Volatile.Read(ref _nativeGeneration)) return;
                sent &= ReplayNativeClick((ushort)key.Vk);
            }
            LogOffThread($"Native key unmatched: action=Replayed vk=0x{key.Vk:X2} count={press.Count} sent={sent}");
        });
        return true;
    }

    private void ApplyNativeReset()
    {
        int generation = Volatile.Read(ref _nativeGeneration);
        if (_appliedNativeGeneration == generation) return;
        _appliedNativeGeneration = generation;
        foreach (var press in _waiting) press.Cancel?.Invoke();
        _waiting.Clear();
        _reports.Clear();
        _lastSearchReport = default;
        _stickySuppressedVirtualKeys.Clear();
        _activeDirectSuppressedVirtualKeys.Clear();
    }
}
