// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;
using RemoteBuddy.Core.Diagnostics;

namespace RemoteBuddy.Platform.Windows.Input;

/// <summary>Suppresses native voice-key side effects for supported remotes.</summary>
public sealed partial class RemoteVoiceKeyGuard(Func<bool> voiceSessionActive, Func<string>? describeVoiceSession = null,
    Func<int, Action, Action>? scheduleNative = null) : IDisposable
{
    private const int F5Key = 0x74;
    private const int BrowserSearchKey = 0xAA;
    private const int BrowserHomeKey = 0xAC;
    private const uint InjectedKeyFlag = 0x10;
    private const long MaxHoldDurationMs = 5000; // Expire a stale hold once the voice session is no longer active.
    private const long AbsoluteMaxHoldDurationMs = 310_000; // Hard safety cap (>5 min) prevents permanent key lock if session status ever wedged.
    internal const int PendingF5DelayMs = 50; // Hold bare physical F5 briefly so a trailing voice trigger can discard it.
    internal const int PostVoiceSuppressionWindowMs = 100; // Suppress trailing physical F5 after voice trigger / session end.

    private static readonly ushort[] ModifierKeys =
    [
        NativeInputSender.VK_LCONTROL,
        NativeInputSender.VK_RCONTROL,
        NativeInputSender.VK_LSHIFT,
        0xA1, // VK_RSHIFT
        NativeInputSender.VK_LMENU,
        NativeInputSender.VK_RMENU,
        NativeInputSender.VK_LWIN,
        NativeInputSender.VK_RWIN
    ];

    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    private IntPtr _hook;
    private volatile bool _armed;
    private long _armedAt;
    private volatile bool _ownsF5;
    private long _holdStartedAt;
    private int _blockedDowns;
    private int _blockedUps;
    private volatile bool _isSuppressionEnabled = true;
    private ushort[] _requiredModifierVks = [];
    private ushort[] _heldShortcutModifierVks = [];
    private int _allowedUsbF5Downs;
    private int _allowedUsbF5Ups;
    private readonly object _suppressedVkLock = new();
    private HashSet<int> _suppressedVirtualKeys = [];
    private int[] _suppressedVirtualKeysSorted = [];
    // Owned exclusively by the WH_KEYBOARD_LL hook thread (never locked in OnKeyboard).
    private readonly Dictionary<(int Vk, bool Consumer), NativePress> _stickySuppressedVirtualKeys = [];
    private int _nativeOwnerThread = Environment.CurrentManagedThreadId;
    private int _nativeGeneration;
    private int _appliedNativeGeneration;
    internal Func<int, Action, Action>? ScheduleNative { get; set; } = scheduleNative;
    private volatile bool _isPhysicalF5SuppressionEnabled;
    private readonly object _f5StateLock = new();
    private bool _pendingF5Active;
    private bool _pendingF5KeyUpReceived;
    private long _pendingF5StartedAt;
    private long _pendingF5Generation;
    private Action? _cancelPendingF5Timer;
    private long _postVoiceSuppressUntil;
    private bool _suppressedPhysicalF5Down;

    public IReadOnlyCollection<int> SuppressedVirtualKeys =>
        Volatile.Read(ref _suppressedVirtualKeysSorted);

    public void SetSuppressedVirtualKeys(IEnumerable<int> virtualKeys)
    {
        var next = new HashSet<int>();
        if (virtualKeys != null)
        {
            foreach (int vk in virtualKeys)
            {
                if (vk > 0 && vk != F5Key)
                    next.Add(vk);
            }
        }
        var sorted = next.OrderBy(static vk => vk).ToArray();
        lock (_suppressedVkLock)
        {
            Volatile.Write(ref _suppressedVirtualKeys, next);
            Volatile.Write(ref _suppressedVirtualKeysSorted, sorted);
        }
    }

    private void SetSingleSuppressedVirtualKey(int vk, bool enabled)
    {
        lock (_suppressedVkLock)
        {
            var current = Volatile.Read(ref _suppressedVirtualKeys);
            if (current.Contains(vk) == enabled) return;
            var next = new HashSet<int>(current);
            if (enabled) next.Add(vk);
            else next.Remove(vk);
            var sorted = next.OrderBy(static k => k).ToArray();
            Volatile.Write(ref _suppressedVirtualKeys, next);
            Volatile.Write(ref _suppressedVirtualKeysSorted, sorted);
        }
    }

    public bool IsT1SearchSuppressionEnabled
    {
        get => Volatile.Read(ref _suppressedVirtualKeys).Contains(BrowserSearchKey);
        set => SetSingleSuppressedVirtualKey(BrowserSearchKey, value);
    }

    public bool IsBrowserHomeSuppressionEnabled
    {
        get => Volatile.Read(ref _suppressedVirtualKeys).Contains(BrowserHomeKey);
        set => SetSingleSuppressedVirtualKey(BrowserHomeKey, value);
    }

    public bool IsPhysicalF5SuppressionEnabled
    {
        get => _isPhysicalF5SuppressionEnabled;
        set => _isPhysicalF5SuppressionEnabled = value;
    }

    internal Func<ushort, bool> IsKeyDownForTest { get; set; } = NativeInputSender.IsKeyPhysicallyDown;
    internal Func<long> GetTickCount64ForTest { get; set; } = static () => Environment.TickCount64;
    internal Func<ushort, bool, bool> SendKeyForTest { get; set; } = NativeInputSender.SendKey;
    internal Func<int, Action, Action>? SchedulePendingF5TimerForTest { get; set; }

    public void BeginShortcutHold(string shortcut)
    {
        BeginShortcutHoldCore(shortcut, allowedUsbDowns: 0, allowedUsbUps: 0, tracksHeldModifiers: true);
    }

    public void BeginUsbShortcutHold(string shortcut, bool isHoldToTalk)
    {
        BeginShortcutHoldCore(shortcut, allowedUsbDowns: 1, allowedUsbUps: isHoldToTalk ? 0 : 1, tracksHeldModifiers: isHoldToTalk);
    }

    private static bool IsModifierVirtualKey(ushort vk) => Array.IndexOf(ModifierKeys, vk) >= 0;

    private void BeginShortcutHoldCore(string shortcut, int allowedUsbDowns, int allowedUsbUps, bool tracksHeldModifiers)
    {
        if (NativeInputSender.TryParseShortcut(shortcut, out var modifiers, out var key))
        {
            if (tracksHeldModifiers)
            {
                var held = new List<ushort>(modifiers.Count + 1);
                foreach (ushort vk in modifiers)
                {
                    if (IsModifierVirtualKey(vk) && !held.Contains(vk))
                        held.Add(vk);
                }
                if (IsModifierVirtualKey(key) && !held.Contains(key))
                    held.Add(key);
                Volatile.Write(ref _heldShortcutModifierVks, held.ToArray());
            }
            else
            {
                Volatile.Write(ref _heldShortcutModifierVks, []);
            }

            if (key == F5Key)
            {
                _requiredModifierVks = modifiers.ToArray();
                Volatile.Write(ref _allowedUsbF5Downs, allowedUsbDowns);
                Volatile.Write(ref _allowedUsbF5Ups, allowedUsbUps);
                _ownsF5 = true;
            }
            else
            {
                _requiredModifierVks = [];
                Volatile.Write(ref _allowedUsbF5Downs, 0);
                Volatile.Write(ref _allowedUsbF5Ups, 0);
                _ownsF5 = false;
            }
        }
        else
        {
            Volatile.Write(ref _heldShortcutModifierVks, []);
            _requiredModifierVks = [];
            Volatile.Write(ref _allowedUsbF5Downs, 0);
            Volatile.Write(ref _allowedUsbF5Ups, 0);
            _ownsF5 = false;
        }
        Volatile.Write(ref _holdStartedAt, GetTickCount64ForTest());
        Interlocked.Exchange(ref _blockedDowns, 0);
        Interlocked.Exchange(ref _blockedUps, 0);
    }

    public void EndShortcutHold()
    {
        if (_ownsF5)
            AppLogger.Info($"F5 hold finished: PhysicalDownsBlocked={Volatile.Read(ref _blockedDowns)}, PhysicalUpsBlocked={Volatile.Read(ref _blockedUps)}", "RemoteVoiceKeyGuard");
        _ownsF5 = false;
        _requiredModifierVks = [];
        Volatile.Write(ref _heldShortcutModifierVks, []);
        Volatile.Write(ref _allowedUsbF5Downs, 0);
        Volatile.Write(ref _allowedUsbF5Ups, 0);
    }

    private bool AreRequiredModifiersDown()
    {
        var modifiers = _requiredModifierVks;
        for (int i = 0; i < modifiers.Length; i++)
        {
            if (!IsKeyDownForTest(modifiers[i])) return false;
        }
        return true;
    }

    private bool IsAnyModifierDown(long now, bool sessionActive)
    {
        var heldModifiers = Volatile.Read(ref _heldShortcutModifierVks);
        if (heldModifiers.Length > 0)
        {
            long heldMs = now - Volatile.Read(ref _holdStartedAt);
            if (heldMs > AbsoluteMaxHoldDurationMs || (heldMs > MaxHoldDurationMs && !sessionActive))
                heldModifiers = [];
        }

        for (int i = 0; i < ModifierKeys.Length; i++)
        {
            ushort vk = ModifierKeys[i];
            if (heldModifiers.Length > 0 && Array.IndexOf(heldModifiers, vk) >= 0)
                continue;
            if (IsKeyDownForTest(vk)) return true;
        }
        return false;
    }

    public bool IsSuppressionEnabled
    {
        get => _isSuppressionEnabled;
        set => _isSuppressionEnabled = value;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookExW(int id, HookProc callback, IntPtr module, uint threadId);
    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? module);

    private HookProc? _rootedCallback;

    // Install on the UI thread, which owns the hook's message pump.
    public bool Install()
    {
        if (_hook != IntPtr.Zero) return true;
        _nativeOwnerThread = Environment.CurrentManagedThreadId;
        _rootedCallback = OnKeyboard;
        _hook = SetWindowsHookExW(13, _rootedCallback, GetModuleHandleW(null), 0);
        return _hook != IntPtr.Zero;
    }

    // Called when a voice trigger arrives from Raw Input or BLE voice session start.
    public bool Arm()
    {
        if (!IsSuppressionEnabled) return false;

        long now = GetTickCount64ForTest();
        Action? cancelPending = null;
        bool absorbedPendingF5 = false;
        long pendingAgeMs = 0;
        lock (_f5StateLock)
        {
            if (_pendingF5Active)
            {
                absorbedPendingF5 = true;
                pendingAgeMs = now - _pendingF5StartedAt;
                _pendingF5Active = false;
                if (!_pendingF5KeyUpReceived)
                {
                    _suppressedPhysicalF5Down = true;
                }
                _pendingF5KeyUpReceived = false;
                _pendingF5Generation++;
                cancelPending = _cancelPendingF5Timer;
                _cancelPendingF5Timer = null;
            }
            Volatile.Write(ref _armedAt, now);
            _armed = true;
            _postVoiceSuppressUntil = Math.Max(_postVoiceSuppressUntil, now + PostVoiceSuppressionWindowMs);
        }

        cancelPending?.Invoke();

        if (absorbedPendingF5)
        {
            LogOffThread($"Remote F5 guard armed; discarded pending F5 held for {pendingAgeMs}ms, tick={now}");
        }
        else
        {
            bool released = SendKeyForTest(F5Key, true);
            LogOffThread($"Remote F5 guard armed; cleanup key-up accepted={released}, tick={now}");
        }
        return true;
    }

    // Disarms F5 session suppression when a resolved session uses bare F5,
    // without disturbing orphaned suppressed key-up tracking or sticky consumer keys.
    public void DisarmF5Session()
    {
        Action? cancelPending = null;
        lock (_f5StateLock)
        {
            _armed = false;
            _postVoiceSuppressUntil = 0;
            if (_pendingF5Active)
            {
                _pendingF5Active = false;
                _pendingF5KeyUpReceived = false;
                _pendingF5Generation++;
                cancelPending = _cancelPendingF5Timer;
                _cancelPendingF5Timer = null;
            }
        }

        cancelPending?.Invoke();
    }

    // Ends the active voice session while keeping a short trailing suppression window
    // for any physical F5 emitted right after voice release when the Xiaomi RC001/RC003 guard is active.
    public void EndVoiceSession()
    {
        long now = GetTickCount64ForTest();
        Action? cancelPending = null;
        lock (_f5StateLock)
        {
            bool shouldExtendPostVoiceWindow = (IsSuppressionEnabled && IsPhysicalF5SuppressionEnabled) || _armed || _pendingF5Active;
            if (_pendingF5Active)
            {
                _pendingF5Active = false;
                if (!_pendingF5KeyUpReceived)
                {
                    _suppressedPhysicalF5Down = true;
                }
                _pendingF5KeyUpReceived = false;
                _pendingF5Generation++;
                cancelPending = _cancelPendingF5Timer;
                _cancelPendingF5Timer = null;
            }
            _armed = false;
            if (shouldExtendPostVoiceWindow)
            {
                _postVoiceSuppressUntil = Math.Max(_postVoiceSuppressUntil, now + PostVoiceSuppressionWindowMs);
            }
        }

        cancelPending?.Invoke();
        EndShortcutHold();
    }

    public void Clear()
    {
        Action? cancelPending;
        lock (_f5StateLock)
        {
            _armed = false;
            _postVoiceSuppressUntil = 0;
            _suppressedPhysicalF5Down = false;
            _pendingF5Active = false;
            _pendingF5KeyUpReceived = false;
            _pendingF5Generation++;
            cancelPending = _cancelPendingF5Timer;
            _cancelPendingF5Timer = null;
        }
        // Crash cleanup can run off-thread. Invalidate callbacks immediately,
        // but touch the dispatcher timers and collections only on their owner.
        Interlocked.Increment(ref _nativeGeneration);
        if (Environment.CurrentManagedThreadId == _nativeOwnerThread) ApplyNativeReset();
        cancelPending?.Invoke();
        EndShortcutHold();
    }

    private Action SchedulePendingF5Timer(int delayMs, Action callback)
    {
        if (SchedulePendingF5TimerForTest is { } custom)
            return custom(delayMs, callback);

        int firedOrCancelled = 0;
        Timer? timer = null;
        timer = new Timer(_ =>
        {
            if (Interlocked.Exchange(ref firedOrCancelled, 1) != 0) return;
            try { timer?.Dispose(); } catch { }
            callback();
        }, null, Timeout.Infinite, Timeout.Infinite);
        timer.Change(delayMs, Timeout.Infinite);

        return () =>
        {
            if (Interlocked.Exchange(ref firedOrCancelled, 1) != 0) return;
            try { timer?.Dispose(); } catch { }
        };
    }

    private void OnPendingF5TimerElapsed(long generation)
    {
        bool shouldReplay = false;
        bool replayUp = false;
        long heldMs = 0;
        long now = GetTickCount64ForTest();
        bool sessionActive = voiceSessionActive();

        lock (_f5StateLock)
        {
            if (!_pendingF5Active || generation != _pendingF5Generation)
                return;

            _pendingF5Active = false;
            _cancelPendingF5Timer = null;
            heldMs = now - _pendingF5StartedAt;

            bool suppressed = sessionActive || _armed || now < _postVoiceSuppressUntil;
            if (suppressed)
            {
                if (!_pendingF5KeyUpReceived)
                {
                    _suppressedPhysicalF5Down = true;
                }
                _pendingF5KeyUpReceived = false;
            }
            else
            {
                shouldReplay = true;
                replayUp = _pendingF5KeyUpReceived;
                _pendingF5KeyUpReceived = false;
            }
        }

        if (!shouldReplay)
        {
            LogOffThread($"Pending F5 discarded on timer expiry (suppressed by voice window), heldMs={heldMs}, tick={now}");
            return;
        }

        bool downSent = SendKeyForTest(F5Key, false);
        bool upSent = !replayUp || SendKeyForTest(F5Key, true);
        LogOffThread($"Pending F5 replayed after {heldMs}ms: downSent={downSent}, replayUp={replayUp}, upSent={upSent}, tick={now}");
    }

    private static void LogOffThread(string detail)
    {
        ThreadPool.QueueUserWorkItem(static entry => AppLogger.Info(entry, "RemoteVoiceKeyGuard"),
            detail, preferLocal: false);
    }

    private IntPtr OnKeyboard(int code, IntPtr message, IntPtr data)
    {
        try
        {
            if (code >= 0)
            {
                int vkCode = Marshal.ReadInt32(data);
                uint flags = (uint)Marshal.ReadInt32(data, 8);
                nuint extra = (nuint)Marshal.ReadIntPtr(data, 16);
                if (vkCode != F5Key)
                {
                    ApplyNativeReset();
                    if (TrySuppressDirectNativeKey(vkCode, message.ToInt64(), flags, extra, out _, out bool handledDirectly))
                    {
                        return (IntPtr)1;
                    }
                    if (handledDirectly)
                    {
                        return CallNextHookEx(_hook, code, message, data);
                    }
                    bool keyConfigured = Volatile.Read(ref _suppressedVirtualKeys).Contains(vkCode);
                    if (keyConfigured || _stickySuppressedVirtualKeys.Count > 0)
                    {
                        bool injected = (flags & InjectedKeyFlag) != 0;
                        // #127: Windows can translate a consumer report into an extended,
                        // injected VK with no scan code. The hook can precede Raw Input.
                        int scanCode = Marshal.ReadInt32(data, 4);
                        bool own = extra == NativeInputSender.SyntheticEventMarker;
                        bool consumer = (flags & ~0x20u) is 0x11 or 0x91 && scanCode == 0 && extra == 0;
                        bool suppress = !own && (!injected || consumer) &&
                            SuppressStickyVirtualKey((vkCode, consumer), message.ToInt64(), keyConfigured);
                        if (keyConfigured || suppress)
                        {
                            long tick = GetTickCount64ForTest();
                            string action = suppress ? "HeldOrBlocked" : "Passed";
                            // Capture state at callback time and keep file I/O off the hook.
                            string detail = vkCode switch
                            {
                                BrowserSearchKey => $"T1 search keyboard hook: action={action}, vk=0x{vkCode:X2}, message=0x{message.ToInt64():X4}, scan=0x{scanCode:X2}, flags=0x{flags:X2}, injected={injected}, t1Ready={keyConfigured}, {describeVoiceSession?.Invoke() ?? $"voiceActive={voiceSessionActive()}"}, tick={tick}",
                                BrowserHomeKey => $"Browser Home keyboard hook: action={action}, vk=0x{vkCode:X2}, message=0x{message.ToInt64():X4}, scan=0x{scanCode:X2}, flags=0x{flags:X2}, injected={injected}, homeGuardEnabled={keyConfigured}, tick={tick}",
                                _ => $"Native remote key hook: action={action}, vk=0x{vkCode:X2}, message=0x{message.ToInt64():X4}, scan=0x{scanCode:X2}, flags=0x{flags:X2}, injected={injected}, configured={keyConfigured}, tick={tick}"
                            };
                            LogOffThread($"{detail}, consumerCandidate={consumer}, own={own}, extraPresent={extra != 0}");
                        }
                        if (suppress) return (IntPtr)1;
                    }
                }

                if (vkCode == F5Key)
                {
                    // Let injected replay and cleanup events through.
                    if ((flags & InjectedKeyFlag) == 0)
                    {
                        long msg = message.ToInt64();
                        bool isKeyUp = msg is 0x101 or 0x105;
                        bool isKeyDown = msg is 0x100 or 0x104;

                        // The app owns the injected F5 until audio drain completes.
                        // Physical repeats can re-trigger the IME; physical key-up
                        // can release the injected hold before our balanced key-up.
                        if (_ownsF5)
                        {
                            long heldMs = GetTickCount64ForTest() - Volatile.Read(ref _holdStartedAt);
                            if (heldMs > AbsoluteMaxHoldDurationMs || (heldMs > MaxHoldDurationMs && !voiceSessionActive()))
                            {
                                _ownsF5 = false;
                            }
                            else
                            {
                                if (isKeyUp)
                                {
                                    if (Interlocked.Decrement(ref _allowedUsbF5Ups) >= 0)
                                    {
                                        return CallNextHookEx(_hook, code, message, data);
                                    }
                                    Interlocked.Increment(ref _allowedUsbF5Ups);
                                    Interlocked.Increment(ref _blockedUps);
                                }
                                else
                                {
                                    if (Volatile.Read(ref _allowedUsbF5Downs) > 0 &&
                                        AreRequiredModifiersDown() &&
                                        Interlocked.Decrement(ref _allowedUsbF5Downs) >= 0)
                                    {
                                        return CallNextHookEx(_hook, code, message, data);
                                    }
                                    Interlocked.Increment(ref _blockedDowns);
                                }
                                return (IntPtr)1;
                            }
                        }

                        bool suppressionEnabled = IsSuppressionEnabled;
                        long now = GetTickCount64ForTest();
                        bool sessionActive = suppressionEnabled && voiceSessionActive();
                        bool anyModifierDown = IsAnyModifierDown(now, sessionActive);
                        bool modifierDown = isKeyDown && anyModifierDown;
                        bool passThrough = false;
                        bool suppress = false;
                        bool schedulePending = false;
                        long pendingGeneration = 0;
                        string? logMessage = null;
                        Action? cancelPending = null;

                        lock (_f5StateLock)
                        {
                            if (!sessionActive && _armed && now - Volatile.Read(ref _armedAt) > 2000)
                                _armed = false;

                            bool inPostVoiceWindow = now < _postVoiceSuppressUntil;
                            bool inVoiceSuppression = sessionActive || _armed || inPostVoiceWindow;

                            if (!suppressionEnabled && !inVoiceSuppression && !_suppressedPhysicalF5Down && !_pendingF5Active)
                            {
                                passThrough = true;
                            }
                            else if (inVoiceSuppression)
                            {
                                if (isKeyDown)
                                {
                                    if (!modifierDown)
                                    {
                                        if (_pendingF5Active)
                                        {
                                            _pendingF5Active = false;
                                            _pendingF5KeyUpReceived = false;
                                            _pendingF5Generation++;
                                            cancelPending = _cancelPendingF5Timer;
                                            _cancelPendingF5Timer = null;
                                        }
                                        _suppressedPhysicalF5Down = true;
                                        suppress = true;
                                        logMessage = $"Physical F5 blocked (voice window): msg=0x{msg:X4}, sessionActive={sessionActive}, armed={_armed}, postVoiceRemainingMs={Math.Max(0, _postVoiceSuppressUntil - now)}, tick={now}";
                                    }
                                }
                                else if (isKeyUp && (_suppressedPhysicalF5Down || (_armed && !anyModifierDown)))
                                {
                                    _armed = false;
                                    _suppressedPhysicalF5Down = false;
                                    suppress = true;
                                }
                            }
                            else if (isKeyUp && _suppressedPhysicalF5Down)
                            {
                                // Consume the orphaned physical key-up for an F5 press that was suppressed
                                // before the voice / post-voice window expired.
                                _suppressedPhysicalF5Down = false;
                                suppress = true;
                            }
                            else if (_pendingF5Active)
                            {
                                if (isKeyUp)
                                {
                                    _pendingF5KeyUpReceived = true;
                                    suppress = true;
                                }
                                else if (isKeyDown)
                                {
                                    suppress = true;
                                }
                            }
                            else if (isKeyDown && suppressionEnabled && IsPhysicalF5SuppressionEnabled && !modifierDown)
                            {
                                _pendingF5Active = true;
                                _pendingF5KeyUpReceived = false;
                                _pendingF5StartedAt = now;
                                pendingGeneration = ++_pendingF5Generation;
                                schedulePending = true;
                                suppress = true;
                                logMessage = $"Physical F5 held for {PendingF5DelayMs}ms (Xiaomi RC001/RC003 guard active), tick={now}";
                            }
                        }

                        if (passThrough) return CallNextHookEx(_hook, code, message, data);

                        cancelPending?.Invoke();

                        if (schedulePending)
                        {
                            long capturedGeneration = pendingGeneration;
                            Action cancel = SchedulePendingF5Timer(PendingF5DelayMs, () => OnPendingF5TimerElapsed(capturedGeneration));
                            bool cancelImmediately = false;
                            lock (_f5StateLock)
                            {
                                if (_pendingF5Active && _pendingF5Generation == capturedGeneration)
                                {
                                    _cancelPendingF5Timer = cancel;
                                }
                                else
                                {
                                    cancelImmediately = true;
                                }
                            }
                            if (cancelImmediately)
                            {
                                cancel();
                            }
                        }

                        if (logMessage != null)
                        {
                            LogOffThread(logMessage);
                        }

                        if (suppress) return (IntPtr)1;
                    }
                }
            }
        }
        catch { }

        return CallNextHookEx(_hook, code, message, data);
    }

    ~RemoteVoiceKeyGuard()
    {
        Dispose(false);
    }

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    private void Dispose(bool disposing)
    {
        Clear();
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        if (disposing)
        {
            GC.KeepAlive(_rootedCallback);
        }
    }
}
