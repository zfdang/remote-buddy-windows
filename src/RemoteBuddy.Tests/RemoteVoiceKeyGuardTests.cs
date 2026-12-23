// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Reflection;
using System.Runtime.InteropServices;
using RemoteBuddy.Platform.Windows.Input;
using Xunit;

namespace RemoteBuddy.Tests;

public class RemoteVoiceKeyGuardTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Clear_InvalidatesQueuedReplayWithoutAnotherHookEvent(bool offThread)
    {
        const int mute = 0xAD;
        var timers = new List<Action>();
        int cancelled = 0;
        int replayed = 0;
        using var guard = new RemoteVoiceKeyGuard(() => false)
        {
            ScheduleNative = (_, callback) =>
            {
                timers.Add(callback);
                return () => cancelled++;
            },
            ReplayNativeClick = _ => { replayed++; return true; }
        };
        guard.SetSuppressedVirtualKeys([mute]);
        void Tap()
        {
            Assert.True(guard.SuppressStickyVirtualKey((mute, true), 0x100, true));
            Assert.True(guard.SuppressStickyVirtualKey((mute, true), 0x101, true));
        }
        Tap();
        if (offThread)
        {
            var thread = new Thread(guard.Clear);
            thread.Start();
            thread.Join();
        }
        else
        {
            guard.Clear();
            Assert.Equal(1, cancelled);
        }
        // A dispatcher callback may already be queued when its timer is stopped.
        timers[0]();
        Assert.Equal(1, cancelled);
        Assert.Equal(0, replayed);
        Tap();
        timers[0]();
        Assert.Equal(0, replayed);
        timers[1]();
        Assert.Equal(1, replayed);
    }

    [Fact]
    public void RemovedCandidate_DoesNotReplayWhenAnotherRemoteStaysConnected()
    {
        Action? timer = null;
        using var guard = new RemoteVoiceKeyGuard(() => false)
        {
            ScheduleNative = (_, callback) => { timer = callback; return () => { }; },
            ReplayNativeClick = _ => throw new InvalidOperationException("Unexpected replay")
        };
        guard.SetSuppressedVirtualKeys([0xAD, 0xAF]);
        Assert.True(guard.SuppressStickyVirtualKey((0xAD, false), 0x100, true));
        guard.SetSuppressedVirtualKeys([0xAF]);
        Assert.NotNull(timer);
        timer();
        Assert.True(guard.SuppressStickyVirtualKey((0xAD, false), 0x101, false));
    }

    [Theory]
    [InlineData(0xAC)] // Browser Home, #127
    [InlineData(0xAD)] // Mute, #142
    public void ConsumerTranslation_BlocksConfiguredPairWithoutConsumingOtherReleases(int vk)
    {
        using var guard = new RemoteVoiceKeyGuard(() => false);
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            bool Blocked(int flags, int scan = 0, nuint extra = 0)
            {
                Marshal.WriteInt32(packet, 0, vk);
                Marshal.WriteInt32(packet, 4, scan);
                Marshal.WriteInt32(packet, 8, flags);
                Marshal.WriteIntPtr(packet, 16, (nint)extra);
                int message = (flags & 0x80) == 0 ? 0x100 : 0x101;
                return (IntPtr)callback.Invoke(guard, [0, (IntPtr)message, packet])! == (IntPtr)1;
            }

            Assert.False(Blocked(0x11));
            guard.ScheduleNative = (_, _) => () => { };
            guard.SetSuppressedVirtualKeys([vk]);
            Assert.False(Blocked(0x11, scan: 1));
            Assert.False(Blocked(0x13));
            Assert.False(Blocked(0x11, extra: 123));
            Assert.True(Blocked(0x31)); // Alt down
            Assert.True(Blocked(0xB1));
            Assert.True(Blocked(0x11));
            Assert.True(Blocked(0xB1)); // Alt changed during press
            Assert.False(Blocked(0x91));
            Assert.True(Blocked(0x31));
            Assert.False(Blocked(0x11, extra: NativeInputSender.SyntheticEventMarker));
            Assert.False(Blocked(0x91, extra: NativeInputSender.SyntheticEventMarker));
            Assert.False(Blocked(0x80));
            guard.SetSuppressedVirtualKeys([]);
            Assert.True(Blocked(0x91));
            Assert.False(Blocked(0x91));
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Fact]
    public void LongVoiceSession_ContinuesToBlockPhysicalF5Repeats()
    {
        using var guard = new RemoteVoiceKeyGuard(() => true) { IsSuppressionEnabled = false };
        guard.BeginShortcutHold("Ctrl+F5");
        typeof(RemoteVoiceKeyGuard).GetField("_holdStartedAt", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(guard, Environment.TickCount64 - 6000);
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Theory]
    [InlineData(0x100, 0, true)]
    [InlineData(0x101, 0x80, true)]
    [InlineData(0x100, 0x10, false)]
    [InlineData(0x101, 0x90, false)]
    public void OwnedF5_BlocksPhysicalEventsButPassesInjectedEvents_AndRestoresOnClear(int message, int flags, bool blocked)
    {
        using var guard = new RemoteVoiceKeyGuard(() => false) { IsSuppressionEnabled = false };
        guard.BeginShortcutHold("Ctrl+F5");
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);
            Marshal.WriteInt32(packet, 8, flags);
            Assert.Equal(blocked, (IntPtr)callback.Invoke(guard, [0, (IntPtr)message, packet])! == (IntPtr)1);
            guard.Clear();
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)message, packet])!);
            guard.BeginShortcutHold("Ctrl+Win");
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)message, packet])!);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Fact]
    public void ActiveGuard_BlocksF5Repeat_ButPreservesPhysicalRelease()
    {
        // Do not install a system hook or inject input in this test.
        bool sessionActive = true;
        using var guard = new RemoteVoiceKeyGuard(() => sessionActive);
        typeof(RemoteVoiceKeyGuard).GetField("_armed", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(guard, true);
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            callback.Invoke(guard, [0, (IntPtr)0x101, packet]);
            Assert.False((bool)typeof(RemoteVoiceKeyGuard).GetField("_armed", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(guard)!);
            sessionActive = false;
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
        }
        finally
        {
            Marshal.FreeHGlobal(packet);
        }
    }

    [Theory]
    [InlineData(true, 0x74, 0, true)]
    [InlineData(false, 0x74, 0, false)]
    [InlineData(true, 0x74, 0x10, false)]
    [InlineData(true, 0x41, 0, false)]
    public void SessionGuard_BeforeRawInputArms_OnlyBlocksPhysicalF5DuringSession(
        bool active, int key, int flags, bool blocked)
    {
        using var guard = new RemoteVoiceKeyGuard(() => active);
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, key);
            Marshal.WriteInt32(packet, 8, flags);
            var result = (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!;
            Assert.Equal(blocked, result == (IntPtr)1);
        }
        finally
        {
            Marshal.FreeHGlobal(packet);
        }
    }

    [Fact]
    public void Guard_WhenSuppressionDisabled_DoesNotArmOrBlockF5()
    {
        using var guard = new RemoteVoiceKeyGuard(() => true)
        {
            IsSuppressionEnabled = false
        };
        guard.Arm();
        Assert.False((bool)typeof(RemoteVoiceKeyGuard).GetField("_armed", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(guard)!);

        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
        }
        finally
        {
            Marshal.FreeHGlobal(packet);
        }
    }

    [Fact]
    public void OwnedF5_ExpiresAfterAbsoluteCeilingEvenIfSessionAppearsActive()
    {
        using var guard = new RemoteVoiceKeyGuard(() => true) { IsSuppressionEnabled = false };
        guard.BeginShortcutHold("Ctrl+F5");
        typeof(RemoteVoiceKeyGuard).GetField("_holdStartedAt", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(guard, Environment.TickCount64 - 315_000);
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Fact]
    public void UsbF5Hold_AllowsInitialVirtualCtrlF5_BlocksRemoteF5RepeatsAndRelease_UntilCleared()
    {
        bool leftCtrlDown = false;
        using var guard = new RemoteVoiceKeyGuard(() => true)
        {
            IsSuppressionEnabled = false,
            IsKeyDownForTest = vk => vk == NativeInputSender.VK_LCONTROL && leftCtrlDown
        };
        guard.BeginUsbShortcutHold("Ctrl+F5", isHoldToTalk: true);

        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);

            // Physical RC003 F5 arriving before USB/IP Ctrl goes down must be blocked without consuming the permit
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);

            // USB/IP Ctrl+F5 press (LCtrl held) is permitted once
            leftCtrlDown = true;
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);

            // Subsequent RC003 F5 repeats and premature RC003 F5 key-up are blocked
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);

            // Clearing guard at session end allows USB/IP F5 release through
            guard.Clear();
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Theory]
    [InlineData(0x100, 0x101)]
    [InlineData(0x104, 0x105)]
    public void T1SearchGuard_BlocksOnlyPhysicalSearchWhileReady(int down, int up)
    {
        using var guard = new RemoteVoiceKeyGuard(() => false);
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);

            bool IsBlocked(int message, int key, int flags = 0)
            {
                Marshal.WriteInt32(packet, 0, key);
                Marshal.WriteInt32(packet, 8, flags);
                return (IntPtr)callback.Invoke(guard, [0, (IntPtr)message, packet])! == (IntPtr)1;
            }

            const int search = 0xAA;
            Assert.False(IsBlocked(down, search));

            guard.ScheduleNative = (_, _) => () => { };
            guard.IsT1SearchSuppressionEnabled = true;
            Assert.False(IsBlocked(up, search)); // The press arrived before the remote was ready.
            Assert.False(IsBlocked(down, 0x5B)); // Left Windows key
            Assert.False(IsBlocked(down, 0xA5)); // Right Alt
            Assert.False(IsBlocked(down, search, 0x10)); // SendInput
            Assert.False(IsBlocked(up, search, 0x10));

            Assert.True(IsBlocked(down, search));
            Assert.True(IsBlocked(down, search));
            Assert.True(IsBlocked(up, search));
            Assert.True(IsBlocked(down, search));

            guard.IsT1SearchSuppressionEnabled = false;
            Assert.True(IsBlocked(up, search)); // Finish consuming the already blocked press.
            Assert.False(IsBlocked(down, search));
            Assert.False(IsBlocked(up, search));
        }
        finally
        {
            Marshal.FreeHGlobal(packet);
        }
    }

    [Theory]
    [InlineData(0x100, 0x101)]
    [InlineData(0x104, 0x105)]
    public void BrowserHomeGuard_BlocksOnlyPhysicalBrowserHomeWhileReady(int down, int up)
    {
        using var guard = new RemoteVoiceKeyGuard(() => false);
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);

            bool IsBlocked(int message, int key, int flags = 0)
            {
                Marshal.WriteInt32(packet, 0, key);
                Marshal.WriteInt32(packet, 8, flags);
                return (IntPtr)callback.Invoke(guard, [0, (IntPtr)message, packet])! == (IntPtr)1;
            }

            const int browserHome = 0xAC;
            const int standardHome = NativeInputSender.VK_HOME;
            const int browserSearch = 0xAA;

            Assert.False(IsBlocked(down, browserHome));

            guard.ScheduleNative = (_, _) => () => { };
            guard.IsBrowserHomeSuppressionEnabled = true;
            Assert.False(IsBlocked(up, browserHome)); // The press arrived before the remote was ready.
            Assert.False(IsBlocked(down, standardHome)); // Physical keyboard Home (VK_HOME)
            Assert.False(IsBlocked(up, standardHome));
            Assert.False(IsBlocked(down, browserSearch));
            Assert.False(IsBlocked(down, browserHome, 0x10)); // SendInput
            Assert.False(IsBlocked(up, browserHome, 0x10));

            Assert.True(IsBlocked(down, browserHome));
            Assert.True(IsBlocked(down, browserHome));
            Assert.True(IsBlocked(up, browserHome));
            Assert.True(IsBlocked(down, browserHome));

            guard.IsBrowserHomeSuppressionEnabled = false;
            Assert.True(IsBlocked(up, browserHome)); // Finish consuming the already blocked press.
            Assert.False(IsBlocked(down, browserHome));
            Assert.False(IsBlocked(up, browserHome));
        }
        finally
        {
            Marshal.FreeHGlobal(packet);
        }
    }

    [Fact]
    public void AppsKey_AllowsKeyboardAndInjectedPressAndRelease()
    {
        using var guard = new RemoteVoiceKeyGuard(() => true);
        guard.Arm();
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, NativeInputSender.VK_APPS);

            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);

            Marshal.WriteInt32(packet, 8, 0x10);
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    private sealed class FakeF5TimerScheduler
    {
        public int ScheduledCount { get; private set; }
        public int CancelledCount { get; private set; }
        public int? LastDelayMs { get; private set; }
        private Action? _pendingCallback;
        public bool HasPending => _pendingCallback != null;

        public Action Schedule(int delayMs, Action callback)
        {
            ScheduledCount++;
            LastDelayMs = delayMs;
            _pendingCallback = callback;
            return () =>
            {
                if (ReferenceEquals(_pendingCallback, callback))
                {
                    _pendingCallback = null;
                    CancelledCount++;
                }
            };
        }

        public void Fire()
        {
            var cb = _pendingCallback;
            _pendingCallback = null;
            cb?.Invoke();
        }
    }

    [Fact]
    public void PhysicalF5_BeforeVoiceTriggerWithin50ms_IsDiscardedAlongWithRelease()
    {
        long now = 1000;
        var scheduler = new FakeF5TimerScheduler();
        var replayed = new List<(ushort Vk, bool IsKeyUp)>();
        using var guard = new RemoteVoiceKeyGuard(() => false)
        {
            IsPhysicalF5SuppressionEnabled = true,
            IsKeyDownForTest = _ => false,
            GetTickCount64ForTest = () => now,
            SendKeyForTest = (vk, up) => { replayed.Add((vk, up)); return true; },
            SchedulePendingF5TimerForTest = scheduler.Schedule
        };

        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);

            // Bare physical F5 arrives before voice trigger: held for 50ms.
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.Equal(RemoteVoiceKeyGuard.PendingF5DelayMs, scheduler.LastDelayMs);
            Assert.True(scheduler.HasPending);

            // Voice trigger arrives 20ms later: cancels timer, discards pending F5, no replay.
            now += 20;
            guard.Arm();
            Assert.False(scheduler.HasPending);
            Assert.Equal(1, scheduler.CancelledCount);
            Assert.Empty(replayed);

            // Matching physical F5 key-up is also suppressed.
            now += 15;
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);
            Assert.Empty(replayed);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Fact]
    public void PhysicalF5_ShortTapWithoutVoice_ReplaysDownAndUpAfter50ms()
    {
        long now = 1000;
        var scheduler = new FakeF5TimerScheduler();
        var replayed = new List<(ushort Vk, bool IsKeyUp)>();
        using var guard = new RemoteVoiceKeyGuard(() => false)
        {
            IsPhysicalF5SuppressionEnabled = true,
            IsKeyDownForTest = _ => false,
            GetTickCount64ForTest = () => now,
            SendKeyForTest = (vk, up) => { replayed.Add((vk, up)); return true; },
            SchedulePendingF5TimerForTest = scheduler.Schedule
        };

        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);

            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            now += 25;
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);
            Assert.Empty(replayed);

            now += 25;
            scheduler.Fire();
            Assert.Equal([(0x74, false), (0x74, true)], replayed);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Fact]
    public void PhysicalF5_LongHoldWithoutVoice_ReplaysDownAt50msAndPassesPhysicalUp()
    {
        long now = 1000;
        var scheduler = new FakeF5TimerScheduler();
        var replayed = new List<(ushort Vk, bool IsKeyUp)>();
        using var guard = new RemoteVoiceKeyGuard(() => false)
        {
            IsPhysicalF5SuppressionEnabled = true,
            IsKeyDownForTest = _ => false,
            GetTickCount64ForTest = () => now,
            SendKeyForTest = (vk, up) => { replayed.Add((vk, up)); return true; },
            SchedulePendingF5TimerForTest = scheduler.Schedule
        };

        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);

            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            now += 50;
            scheduler.Fire();
            Assert.Equal([(0x74, false)], replayed);

            // Physical release after replay passes through untouched.
            now += 100;
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Fact]
    public void PhysicalF5_AfterVoiceSessionEnds_BlockedWithin100msAndAllowedAfter()
    {
        long now = 2000;
        var scheduler = new FakeF5TimerScheduler();
        var replayed = new List<(ushort Vk, bool IsKeyUp)>();
        using var guard = new RemoteVoiceKeyGuard(() => false)
        {
            IsPhysicalF5SuppressionEnabled = true,
            IsKeyDownForTest = _ => false,
            GetTickCount64ForTest = () => now,
            SendKeyForTest = (vk, up) => { replayed.Add((vk, up)); return true; },
            SchedulePendingF5TimerForTest = scheduler.Schedule
        };

        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);

            guard.EndVoiceSession();

            // 90ms after voice ended: inside 100ms post-voice window -> blocked without scheduling replay.
            now += 90;
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.Equal(0, scheduler.ScheduledCount);

            // Key-up arrives at 120ms (after window expired): orphaned up for suppressed down is still blocked.
            now += 30;
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);
            Assert.Empty(replayed);

            // Fresh press after the 100ms window enters normal 50ms hold-and-replay.
            now += 20;
            Assert.Equal((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.Equal(1, scheduler.ScheduledCount);
            now += 50;
            scheduler.Fire();
            Assert.Equal([(0x74, false)], replayed);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Theory]
    [InlineData(NativeInputSender.VK_LCONTROL)]
    [InlineData(NativeInputSender.VK_LSHIFT)]
    [InlineData(NativeInputSender.VK_LMENU)]
    [InlineData(NativeInputSender.VK_LWIN)]
    public void PhysicalF5_WithModifierHeld_PassesThroughImmediately(ushort modifierVk)
    {
        var scheduler = new FakeF5TimerScheduler();
        using var guard = new RemoteVoiceKeyGuard(() => false)
        {
            IsPhysicalF5SuppressionEnabled = true,
            IsKeyDownForTest = vk => vk == modifierVk,
            SchedulePendingF5TimerForTest = scheduler.Schedule
        };

        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);

            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);
            Assert.Equal(0, scheduler.ScheduledCount);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Fact]
    public void PhysicalF5_WhenXiaomiGuardDisabled_PassesThroughImmediately()
    {
        var scheduler = new FakeF5TimerScheduler();
        using var guard = new RemoteVoiceKeyGuard(() => false)
        {
            IsPhysicalF5SuppressionEnabled = false,
            IsKeyDownForTest = _ => false,
            SchedulePendingF5TimerForTest = scheduler.Schedule
        };

        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);

            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);
            Assert.Equal(0, scheduler.ScheduledCount);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Fact]
    public void EndVoiceSession_WhenXiaomiGuardDisabled_DoesNotBlockPhysicalF5()
    {
        long now = 3000;
        var scheduler = new FakeF5TimerScheduler();
        using var guard = new RemoteVoiceKeyGuard(() => false)
        {
            IsPhysicalF5SuppressionEnabled = false,
            IsKeyDownForTest = _ => false,
            GetTickCount64ForTest = () => now,
            SchedulePendingF5TimerForTest = scheduler.Schedule
        };

        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);

            guard.EndVoiceSession();
            now += 10;

            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);
            Assert.Equal(0, scheduler.ScheduledCount);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Theory]
    [InlineData(NativeInputSender.VK_LCONTROL)]
    [InlineData(NativeInputSender.VK_LSHIFT)]
    [InlineData(NativeInputSender.VK_LMENU)]
    [InlineData(NativeInputSender.VK_LWIN)]
    public void PhysicalF5_WithModifierHeld_PassesThroughDuringActiveVoiceAndPostVoiceWindow(ushort modifierVk)
    {
        long now = 4000;
        bool sessionActive = true;
        var scheduler = new FakeF5TimerScheduler();
        using var guard = new RemoteVoiceKeyGuard(() => sessionActive)
        {
            IsPhysicalF5SuppressionEnabled = true,
            IsKeyDownForTest = vk => vk == modifierVk,
            GetTickCount64ForTest = () => now,
            SendKeyForTest = (_, _) => true,
            SchedulePendingF5TimerForTest = scheduler.Schedule
        };

        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
            Marshal.WriteInt32(packet, 0, 0x74);

            // During active voice session (and armed)
            guard.Arm();
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);

            // During 100ms post-voice suppression window
            sessionActive = false;
            guard.EndVoiceSession();
            now += 20;
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x100, packet])!);
            Assert.NotEqual((IntPtr)1, (IntPtr)callback.Invoke(guard, [0, (IntPtr)0x101, packet])!);
            Assert.Equal(0, scheduler.ScheduledCount);
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Fact]
    public void PhysicalF5_GlobalF5WithNonF5NativeVoice_BlocksPreVoiceDuringVoiceAndPostVoiceWindow()
    {
        long now = 5000;
        bool sessionActive = false;
        int sentKeys = 0;
        var scheduler = new FakeF5TimerScheduler();
        using var guard = new RemoteVoiceKeyGuard(() => sessionActive)
        {
            IsSuppressionEnabled = true,
            IsPhysicalF5SuppressionEnabled = true,
            IsKeyDownForTest = _ => false,
            GetTickCount64ForTest = () => now,
            SendKeyForTest = (_, _) => { sentKeys++; return true; },
            SchedulePendingF5TimerForTest = scheduler.Schedule
        };

        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            bool SendF5(int msg, int flags = 0)
            {
                for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
                Marshal.WriteInt32(packet, 0, 0x74);
                Marshal.WriteInt32(packet, 8, flags);
                return (IntPtr)callback.Invoke(guard, [0, (IntPtr)msg, packet])! == (IntPtr)1;
            }

            // 1. Physical F5 down 10ms before voice session starts is held in the 50ms pending window.
            Assert.True(SendF5(0x100));
            Assert.Equal(1, scheduler.ScheduledCount);

            // 2. Voice session starts (app-native Ctrl+M); Arm absorbs the pending F5 without replaying it.
            now += 10;
            sessionActive = true;
            Assert.True(guard.Arm());
            Assert.Equal(0, sentKeys);

            // 3. Physical F5 down/up during voice session is blocked; injected F5 passes through.
            Assert.True(SendF5(0x100));
            Assert.True(SendF5(0x101));
            Assert.False(SendF5(0x100, flags: 0x10));
            Assert.False(SendF5(0x101, flags: 0x10));

            // 4. Voice session ends and suppression is flipped off (e.g., native voice disabled or global F5 restored).
            //    Physical F5 arriving 10ms later must still be blocked by the 100ms post-voice window.
            now += 100;
            sessionActive = false;
            guard.EndVoiceSession();
            guard.IsSuppressionEnabled = false;
            now += 10;
            Assert.True(SendF5(0x100));
            Assert.True(SendF5(0x101));

            // 5. After the 100ms post-voice window expires (150ms total), physical F5 passes through.
            now += 140;
            Assert.False(SendF5(0x100));
            Assert.False(SendF5(0x101));
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Fact]
    public void HeldNativeComboShortcut_StillBlocksPhysicalF5_WhileAllowingOtherUserModifiersAndPostSessionCombo()
    {
        long now = 6000;
        bool sessionActive = true;
        bool shiftHeldByUser = false;
        using var guard = new RemoteVoiceKeyGuard(() => sessionActive)
        {
            IsSuppressionEnabled = true,
            IsPhysicalF5SuppressionEnabled = true,
            IsKeyDownForTest = vk => vk == NativeInputSender.VK_LCONTROL || (shiftHeldByUser && vk == NativeInputSender.VK_LSHIFT),
            GetTickCount64ForTest = () => now,
            SendKeyForTest = (_, _) => true,
            SchedulePendingF5TimerForTest = new FakeF5TimerScheduler().Schedule
        };

        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            bool SendF5(int msg)
            {
                for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
                Marshal.WriteInt32(packet, 0, 0x74);
                return (IntPtr)callback.Invoke(guard, [0, (IntPtr)msg, packet])! == (IntPtr)1;
            }

            // Remote Buddy holds Ctrl+M for a native Hold session; Ctrl must not let physical F5 leak.
            guard.BeginShortcutHold("Ctrl+M");
            Assert.True(SendF5(0x100));
            Assert.True(SendF5(0x101));

            // Another modifier genuinely held by the user (Shift) still allows F5 combo through.
            shiftHeldByUser = true;
            Assert.False(SendF5(0x100));
            shiftHeldByUser = false;

            // After session ends, EndVoiceSession clears held modifiers so genuine user Ctrl+F5 passes through.
            sessionActive = false;
            guard.EndVoiceSession();
            now += 10;
            Assert.False(SendF5(0x100));
            Assert.False(SendF5(0x101));
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Fact]
    public void HeldModifierOnlyShortcut_StillBlocksPhysicalF5()
    {
        long now = 7000;
        using var guard = new RemoteVoiceKeyGuard(() => true)
        {
            IsSuppressionEnabled = true,
            IsPhysicalF5SuppressionEnabled = true,
            IsKeyDownForTest = vk => vk is NativeInputSender.VK_LCONTROL or NativeInputSender.VK_LWIN,
            GetTickCount64ForTest = () => now,
            SendKeyForTest = (_, _) => true,
            SchedulePendingF5TimerForTest = new FakeF5TimerScheduler().Schedule
        };

        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            bool SendF5(int msg)
            {
                for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
                Marshal.WriteInt32(packet, 0, 0x74);
                return (IntPtr)callback.Invoke(guard, [0, (IntPtr)msg, packet])! == (IntPtr)1;
            }

            guard.BeginShortcutHold("Ctrl+Win");
            Assert.True(SendF5(0x100));
            Assert.True(SendF5(0x101));
        }
        finally { Marshal.FreeHGlobal(packet); }
    }

    [Theory]
    [InlineData(0x100, 0x101)]
    [InlineData(0x104, 0x105)]
    public void SetSuppressedVirtualKeys_BlocksPhysicalMediaAndNavKeys_PassesInjectedAndUnconfigured_AndConsumesStickyUp(int down, int up)
    {
        using var guard = new RemoteVoiceKeyGuard(() => false);
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);

            bool IsBlocked(int message, int key, int flags = 0)
            {
                Marshal.WriteInt32(packet, 0, key);
                Marshal.WriteInt32(packet, 8, flags);
                return (IntPtr)callback.Invoke(guard, [0, (IntPtr)message, packet])! == (IntPtr)1;
            }

            const int browserBack = 0xA6;
            const int volumeMute = 0xAD;
            const int volumeDown = 0xAE;
            const int volumeUp = 0xAF;
            const int browserHome = 0xAC;
            const int f5 = 0x74;
            const int space = 0x20;

            // F5 (0x74) is handled by dedicated Xiaomi voice guard and ignored by SetSuppressedVirtualKeys.
            guard.ScheduleNative = (_, _) => () => { };
            guard.SetSuppressedVirtualKeys([volumeMute, volumeDown, volumeUp, browserBack, f5]);
            Assert.Equal([browserBack, volumeMute, volumeDown, volumeUp], guard.SuppressedVirtualKeys);

            // Orphan key-up before any blocked key-down passes through.
            Assert.False(IsBlocked(up, volumeMute));

            // Physical configured keys are blocked on down and up.
            foreach (int vk in new[] { browserBack, volumeMute, volumeDown, volumeUp })
            {
                Assert.True(IsBlocked(down, vk));
                Assert.True(IsBlocked(down, vk)); // auto-repeat
                Assert.True(IsBlocked(up, vk));
            }

            // Injected (SendInput) events always pass through even for configured VKs.
            Assert.False(IsBlocked(down, volumeMute, 0x10));
            Assert.False(IsBlocked(up, volumeMute, 0x10));
            Assert.False(IsBlocked(down, volumeUp, 0x10));
            Assert.False(IsBlocked(up, volumeUp, 0x10));

            // Unconfigured keys (including Space, BrowserHome when not in set, and F5) pass through.
            Assert.False(IsBlocked(down, space));
            Assert.False(IsBlocked(up, space));
            Assert.False(IsBlocked(down, browserHome));
            Assert.False(IsBlocked(down, f5));

            // Sticky key-up: if a key is pressed while suppressed and then removed from the set,
            // its matching release is still consumed once, after which presses pass through.
            Assert.True(IsBlocked(down, volumeMute));
            guard.SetSuppressedVirtualKeys([]);
            Assert.Empty(guard.SuppressedVirtualKeys);
            Assert.True(IsBlocked(up, volumeMute));
            Assert.False(IsBlocked(down, volumeMute));
            Assert.False(IsBlocked(up, volumeMute));

            // Clear() resets sticky state so a subsequent physical key-up is not swallowed.
            guard.SetSuppressedVirtualKeys([volumeMute]);
            Assert.True(IsBlocked(down, volumeMute));
            guard.SetSuppressedVirtualKeys([]);
            guard.Clear();
            Assert.False(IsBlocked(up, volumeMute));
        }
        finally
        {
            Marshal.FreeHGlobal(packet);
        }
    }

    [Theory]
    [InlineData(0x100, 0x101)]
    [InlineData(0x104, 0x105)]
    public void DirectSuppress_BlocksVK_APPSWithoutReplayAndDispatchesButtonEdges(int down, int up)
    {
        const int vkApps = 0x5D;
        var events = new List<(int Vk, bool Down)>();
        var heldModifiers = new HashSet<ushort>();
        using var guard = new RemoteVoiceKeyGuard(() => false)
        {
            ScheduleNative = (_, _) => () => { },
            ReplayNativeClick = _ => throw new InvalidOperationException("Direct suppression must not replay"),
            DirectNativeKeyEvent = (vk, isDown) => events.Add((vk, isDown)),
            IsKeyDownForTest = heldModifiers.Contains
        };
        var callback = typeof(RemoteVoiceKeyGuard).GetMethod("OnKeyboard", BindingFlags.Instance | BindingFlags.NonPublic)!;
        IntPtr packet = Marshal.AllocHGlobal(24);
        try
        {
            bool IsBlocked(int message, int flags = 0, nuint extra = 0)
            {
                for (int i = 0; i < 24; i++) Marshal.WriteByte(packet, i, 0);
                Marshal.WriteInt32(packet, 0, vkApps);
                Marshal.WriteInt32(packet, 4, 0x5D);
                Marshal.WriteInt32(packet, 8, flags);
                Marshal.WriteIntPtr(packet, 16, (nint)extra);
                return (IntPtr)callback.Invoke(guard, [0, (IntPtr)message, packet])! == (IntPtr)1;
            }

            guard.SetSuppressedVirtualKeys([]);
            guard.SetDirectlySuppressedVirtualKeys([vkApps, 0x74]);
            Assert.Equal([vkApps], guard.DirectlySuppressedVirtualKeys); // F5 is excluded.

            // Injected, synthetic, and Alt-modified events must pass through without dispatching or sticking.
            Assert.False(IsBlocked(down, flags: 0x10));
            Assert.False(IsBlocked(down, extra: NativeInputSender.SyntheticEventMarker));
            Assert.False(IsBlocked(down, flags: 0x20));
            Assert.False(IsBlocked(up, flags: 0x80));
            Assert.Empty(events);

            // Ctrl/Shift/Win-modified physical keyboard shortcuts must pass through cleanly,
            // including key-up after the modifier is released first.
            ushort[] modifiers =
            [
                NativeInputSender.VK_LCONTROL,
                NativeInputSender.VK_RCONTROL,
                NativeInputSender.VK_LSHIFT,
                0xA1, // VK_RSHIFT
                NativeInputSender.VK_LWIN,
                NativeInputSender.VK_RWIN
            ];
            foreach (ushort modifier in modifiers)
            {
                heldModifiers.Add(modifier);
                Assert.False(IsBlocked(down));
                heldModifiers.Remove(modifier);
                Assert.False(IsBlocked(up, flags: 0x80));
            }
            Assert.Empty(events);

            Assert.True(IsBlocked(down));
            Assert.True(IsBlocked(down)); // hardware auto-repeat
            // Pressing a modifier mid-hold still consumes and dispatches the balanced key-up.
            heldModifiers.Add(NativeInputSender.VK_LCONTROL);
            Assert.True(IsBlocked(up, flags: 0x80));
            heldModifiers.Remove(NativeInputSender.VK_LCONTROL);
            Assert.Equal([(vkApps, true), (vkApps, true), (vkApps, false)], events);

            // Clearing DirectSuppress mid-hold still consumes and dispatches the balanced key-up.
            Assert.True(IsBlocked(down));
            guard.SetDirectlySuppressedVirtualKeys([]);
            Assert.True(IsBlocked(up, flags: 0x80));
            Assert.False(IsBlocked(down));
            Assert.Equal([(vkApps, true), (vkApps, true), (vkApps, false), (vkApps, true), (vkApps, false)], events);
        }
        finally
        {
            Marshal.FreeHGlobal(packet);
        }
    }
}
