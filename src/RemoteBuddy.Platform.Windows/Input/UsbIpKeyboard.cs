// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using HIDMaestro;
using RemoteBuddy.Core.Diagnostics;

namespace RemoteBuddy.Platform.Windows.Input;

public enum UsbShortcutResult
{
    Sent,
    Conflict,
    KeyLimit,
    Unsupported,
    DeviceFailure
}

public interface IUsbKeyboardSender : IDisposable
{
    bool IsReady { get; }
    UsbShortcutResult SendShortcut(string shortcut, bool hold);
    bool SendUp(string shortcut);
    bool Release();
    bool SendClick(string shortcut);
    bool SendKey(ushort virtualKey, bool isKeyUp);
}

/// <summary>Submits merged 6KRO keyboard states through the signed USB/IP controller.</summary>
public sealed class UsbIpKeyboard : IUsbKeyboardSender, IDisposable
{
    private const int MaxSimultaneousKeys = 6;

    private readonly object _sync = new();
    private readonly Action<byte, byte[]>? _submitOverride;
    private readonly int _clickHoldMs;
    private readonly int[] _shortcutModifierCounts = new int[8];
    private readonly Dictionary<byte, int> _shortcutKeyCounts = [];
    private readonly List<byte> _shortcutKeyOrder = [];
    private readonly List<byte> _directKeyOrder = [];
    private byte _directModifiers;
    private HMContext? _context;
    private HMController? _keyboard;
    private bool _anyHeld;
    private bool _disposed;

    public UsbIpKeyboard()
        : this(submitForTest: null, clickHoldMs: 45)
    {
    }

    internal UsbIpKeyboard(Action<byte, byte[]>? submitForTest, int clickHoldMs = 0)
    {
        _submitOverride = submitForTest;
        _clickHoldMs = Math.Max(0, clickHoldMs);
    }

    public bool IsReady
    {
        get { lock (_sync) return !_disposed && HasControllerLocked(); }
    }

    private bool HasControllerLocked() => _keyboard != null || _submitOverride != null;

    private string? _devicePath;

    private static IEnumerable<string> KeyboardPaths() =>
        HidDeviceReader.EnumerateHidDevicePaths().Where(path =>
            path.Contains("VID_FFFF&PID_0001", StringComparison.OrdinalIgnoreCase));

    // SetupAPI enumeration belongs on the driver worker, never on the input path.
    public bool IsDevicePresent() => _devicePath != null &&
        KeyboardPaths().Contains(_devicePath, StringComparer.OrdinalIgnoreCase);

    public bool TryLoad()
    {
        lock (_sync)
        {
            if (_disposed) return false;
            if (_context != null || _submitOverride != null) return true;
            try
            {
                LoadDriverAndProfile();
                return true;
            }
            catch (Exception error)
            {
                AppLogger.Error("USB/IP keyboard load failed", error, nameof(UsbIpKeyboard));
                ResetControllerLocked();
                return false;
            }
        }
    }

    public bool TryActivate()
    {
        lock (_sync)
        {
            if (!TryLoad()) return false;
            if (HasControllerLocked()) return true;
            try
            {
                var profile = _context!.GetProfile("remote-buddy-keyboard")
                    ?? throw new InvalidOperationException("Could not load the generic USB keyboard profile.");
                var existing = KeyboardPaths().ToHashSet(StringComparer.OrdinalIgnoreCase);
                _keyboard = _context.CreateController(profile, "remote-buddy-keyboard", HMBackend.Usbip);
                // Wait for Windows to enumerate our new HID interface without typing a test key.
                for (int attempt = 0; attempt < 30; attempt++)
                {
                    _devicePath = KeyboardPaths().FirstOrDefault(path => !existing.Contains(path));
                    if (_devicePath != null) return true;
                    Thread.Sleep(100);
                }
                throw new TimeoutException("USB/IP keyboard HID interface did not appear.");
            }
            catch (Exception error)
            {
                ResetControllerLocked();
                AppLogger.Error("USB/IP keyboard activation failed", error, nameof(UsbIpKeyboard));
                return false;
            }
        }
    }

    public bool SendDown(string shortcut) => SendShortcut(shortcut, hold: true) == UsbShortcutResult.Sent;

    public bool SendClick(string shortcut) => SendShortcut(shortcut, hold: false) == UsbShortcutResult.Sent;

    public UsbShortcutResult SendShortcut(string shortcut, bool hold)
    {
        if (!TryEncodeShortcut(shortcut, out byte modifiers, out byte key))
        {
            AppLogger.Warn($"Unsupported USB/IP keyboard shortcut '{shortcut}'.", nameof(UsbIpKeyboard));
            return UsbShortcutResult.Unsupported;
        }

        lock (_sync)
        {
            if (_disposed || !HasControllerLocked()) return UsbShortcutResult.DeviceFailure;
            if (!hold && (key == 0 ? (HeldModifiers() & modifiers) == modifiers : IsHeld(key)))
                return RejectConflict("key already held");
            if (!HasRoomForKey(key))
            {
                AppLogger.Warn("USB/IP shortcut rejected: six-key limit", nameof(UsbIpKeyboard));
                return UsbShortcutResult.KeyLimit;
            }
            if ((HeldModifiers() & ~modifiers) != 0) return RejectConflict("conflicting modifier");
            try
            {
                for (int bit = 0; bit < 8; bit++)
                {
                    if ((modifiers & (1 << bit)) != 0)
                        _shortcutModifierCounts[bit]++;
                }
                if (key != 0)
                {
                    if (_shortcutKeyCounts.TryGetValue(key, out int count))
                        _shortcutKeyCounts[key] = count + 1;
                    else
                    {
                        _shortcutKeyCounts[key] = 1;
                        _shortcutKeyOrder.Add(key);
                    }
                }
                SubmitMergedReportLocked();
                if (hold) return UsbShortcutResult.Sent;
                if (_clickHoldMs > 0) Thread.Sleep(_clickHoldMs);
                return SendUp(shortcut) ? UsbShortcutResult.Sent : UsbShortcutResult.DeviceFailure;
            }
            catch (Exception error)
            {
                AppLogger.Error("USB/IP keyboard press failed", error, nameof(UsbIpKeyboard));
                ResetControllerLocked();
                return UsbShortcutResult.DeviceFailure;
            }
        }
    }

    public bool SendUp(string shortcut)
    {
        if (!TryEncodeShortcut(shortcut, out byte modifiers, out byte key))
        {
            AppLogger.Warn($"Unsupported USB/IP keyboard shortcut '{shortcut}'.", nameof(UsbIpKeyboard));
            return false;
        }

        lock (_sync)
        {
            if (_disposed || !HasControllerLocked()) return false;
            try
            {
                for (int bit = 0; bit < 8; bit++)
                {
                    if ((modifiers & (1 << bit)) != 0 && _shortcutModifierCounts[bit] > 0)
                        _shortcutModifierCounts[bit]--;
                }
                if (key != 0 && _shortcutKeyCounts.TryGetValue(key, out int count))
                {
                    if (count <= 1)
                    {
                        _shortcutKeyCounts.Remove(key);
                        _shortcutKeyOrder.Remove(key);
                    }
                    else
                    {
                        _shortcutKeyCounts[key] = count - 1;
                    }
                }
                SubmitMergedReportLocked();
                return true;
            }
            catch (Exception error)
            {
                AppLogger.Error("USB/IP keyboard release failed", error, nameof(UsbIpKeyboard));
                ResetControllerLocked();
                return false;
            }
        }
    }

    public bool SendKey(ushort virtualKey, bool isKeyUp)
    {
        if (!TryEncodeVirtualKey(virtualKey, out byte modifierBit, out byte key))
        {
            AppLogger.Warn($"Unsupported USB/IP virtual key 0x{virtualKey:X2}.", nameof(UsbIpKeyboard));
            return false;
        }

        lock (_sync)
        {
            if (_disposed || !HasControllerLocked()) return false;
            if (!isKeyUp && !HasRoomForKey(key))
            {
                AppLogger.Warn("USB/IP direct key rejected: six-key limit", nameof(UsbIpKeyboard));
                return false;
            }
            try
            {
                if (isKeyUp)
                {
                    if (modifierBit != 0)
                        _directModifiers &= (byte)~modifierBit;
                    if (key != 0)
                        _directKeyOrder.Remove(key);
                }
                else
                {
                    if (modifierBit != 0)
                        _directModifiers |= modifierBit;
                    if (key != 0 && !_directKeyOrder.Contains(key))
                        _directKeyOrder.Add(key);
                }
                SubmitMergedReportLocked();
                return true;
            }
            catch (Exception error)
            {
                AppLogger.Error($"USB/IP keyboard key {(isKeyUp ? "up" : "down")} failed", error, nameof(UsbIpKeyboard));
                ResetControllerLocked();
                return false;
            }
        }
    }

    public bool Release()
    {
        lock (_sync)
        {
            if (!_anyHeld || !HasControllerLocked())
            {
                ClearHeldStateLocked();
                return true;
            }
            try
            {
                SubmitReportLocked(0, []);
                ClearHeldStateLocked();
                return true;
            }
            catch (Exception error)
            {
                AppLogger.Error("USB/IP keyboard release failed", error, nameof(UsbIpKeyboard));
                ResetControllerLocked();
                return false;
            }
        }
    }

    private static UsbShortcutResult RejectConflict(string reason)
    {
        AppLogger.Warn($"USB/IP shortcut rejected: {reason}", nameof(UsbIpKeyboard));
        return UsbShortcutResult.Conflict;
    }

    private bool IsHeld(byte key) => _shortcutKeyCounts.ContainsKey(key) || _directKeyOrder.Contains(key);

    private bool HasRoomForKey(byte key) => key == 0 || IsHeld(key) ||
        _shortcutKeyOrder.Count + _directKeyOrder.Count(k => !_shortcutKeyCounts.ContainsKey(k)) < MaxSimultaneousKeys;

    private byte HeldModifiers()
    {
        byte modifiers = _directModifiers;
        for (int bit = 0; bit < 8; bit++)
        {
            if (_shortcutModifierCounts[bit] > 0)
                modifiers |= (byte)(1 << bit);
        }

        return modifiers;
    }

    private void SubmitMergedReportLocked()
    {
        byte modifiers = HeldModifiers();
        List<byte> keys = new(MaxSimultaneousKeys);
        foreach (byte usage in _shortcutKeyOrder)
        {
            if (keys.Count >= MaxSimultaneousKeys) break;
            keys.Add(usage);
        }
        foreach (byte usage in _directKeyOrder)
        {
            if (keys.Count >= MaxSimultaneousKeys) break;
            if (!_shortcutKeyCounts.ContainsKey(usage))
                keys.Add(usage);
        }

        SubmitReportLocked(modifiers, keys.ToArray());
        _anyHeld = modifiers != 0 || keys.Count > 0;
    }

    private void SubmitReportLocked(byte modifiers, byte[] keys)
    {
        if (_submitOverride != null)
        {
            _submitOverride(modifiers, keys);
            return;
        }

        var hmKeys = new HMKey[keys.Length];
        for (int i = 0; i < keys.Length; i++)
            hmKeys[i] = (HMKey)keys[i];
        _keyboard!.SubmitKeyboard((HMKeyModifiers)modifiers, hmKeys);
    }

    private void ClearHeldStateLocked()
    {
        Array.Clear(_shortcutModifierCounts);
        _shortcutKeyCounts.Clear();
        _shortcutKeyOrder.Clear();
        _directKeyOrder.Clear();
        _directModifiers = 0;
        _anyHeld = false;
    }

    private void LoadDriverAndProfile()
    {
        _context = new HMContext(HMBackend.Usbip);
        // Load only Buddy's generic keyboard profile. The SDK's default
        // profiles represent named physical devices.
        string directory = Directory.CreateTempSubdirectory("remote-buddy-keyboard-").FullName;
        string profilePath = Path.Combine(directory, "keyboard.json");
        try
        {
            File.WriteAllText(profilePath, """
                {
                  "id": "remote-buddy-keyboard",
                  "name": "Remote Buddy Keyboard",
                  "vendor": "Remote Buddy",
                  "vid": "0xFFFF",
                  "pid": "0x0001",
                  "productString": "Remote Buddy Keyboard",
                  "manufacturerString": "Remote Buddy",
                  "type": "keyboard",
                  "connection": "usb",
                  "backend": "usbip",
                  "descriptor": "05010906a101050719e029e7150025019508750181029501750881010507190029ff150026ff00950675088100050819012905950575019102950175039101c0"
                }
                """);
            _context.LoadProfilesFromDirectory(directory);
            if (_context.GetProfile("remote-buddy-keyboard") == null)
                throw new InvalidOperationException("Could not load the generic USB keyboard profile.");
            if (!_context.IsDriverInstalled) _context.InstallDriver();
        }
        finally
        {
            try { if (File.Exists(profilePath)) File.Delete(profilePath); } catch { }
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    public static bool TryEncodeShortcut(string shortcut, out byte modifiers, out byte key)
    {
        modifiers = 0;
        key = 0;
        if (!NativeInputSender.TryParseShortcut(shortcut, out var virtualModifiers, out ushort virtualKey))
            return false;

        foreach (ushort modifier in virtualModifiers)
        {
            modifiers |= MapModifierVirtualKeyToBit(modifier);
        }

        key = MapVirtualKeyToHidUsage(virtualKey);
        return virtualKey == 0 ? modifiers != 0 : key != 0;
    }

    public static bool TryEncodeVirtualKey(ushort virtualKey, out byte modifierBit, out byte key)
    {
        modifierBit = MapModifierVirtualKeyToBit(virtualKey);
        if (modifierBit != 0)
        {
            key = 0;
            return true;
        }

        key = MapVirtualKeyToHidUsage(virtualKey);
        return key != 0;
    }

    private static byte MapModifierVirtualKeyToBit(ushort virtualKey) => virtualKey switch
    {
        0x11 or 0xA2 => 0x01, // Left Ctrl
        0x10 or 0xA0 => 0x02, // Left Shift
        0x12 or 0xA4 => 0x04, // Left Alt
        0x5B => 0x08,         // Left Windows
        0xA3 => 0x10,         // Right Ctrl
        0xA1 => 0x20,         // Right Shift
        0xA5 => 0x40,         // Right Alt
        0x5C => 0x80,         // Right Windows
        _ => 0
    };

    private static byte MapVirtualKeyToHidUsage(ushort virtualKey) => virtualKey switch
    {
        >= 'A' and <= 'Z' => (byte)(0x04 + virtualKey - 'A'),
        >= '1' and <= '9' => (byte)(0x1E + virtualKey - '1'),
        '0' => 0x27,
        >= 0x70 and <= 0x7B => (byte)(0x3A + virtualKey - 0x70), // F1–F12
        >= 0x7C and <= 0x87 => (byte)(0x68 + virtualKey - 0x7C), // F13–F24
        0x0D => 0x28, 0x1B => 0x29, 0x08 => 0x2A, 0x09 => 0x2B, 0x20 => 0x2C,
        0xBD => 0x2D, 0xBB => 0x2E, 0xDB => 0x2F, 0xDD => 0x30, 0xDC => 0x31,
        0xBA => 0x33, 0xDE => 0x34, 0xC0 => 0x35, 0xBC => 0x36, 0xBE => 0x37, 0xBF => 0x38,
        0x2D => 0x49, 0x24 => 0x4A, 0x21 => 0x4B, 0x2E => 0x4C, 0x23 => 0x4D, 0x22 => 0x4E,
        0x27 => 0x4F, 0x25 => 0x50, 0x28 => 0x51, 0x26 => 0x52, 0x5D => 0x65,
        _ => 0
    };

    public void Dispose()
    {
        lock (_sync)
        {
            _disposed = true;
            ResetControllerLocked();
        }
    }

    private void ResetControllerLocked()
    {
        var keyboard = _keyboard;
        var context = _context;
        _keyboard = null;
        _devicePath = null;
        _context = null;
        try
        {
            if (_anyHeld)
            {
                if (_submitOverride != null) _submitOverride(0, []);
                else keyboard?.SubmitKeyboard(HMKeyModifiers.None, []);
            }
            keyboard?.Dispose();
        }
        catch (Exception error)
        {
            AppLogger.Error("USB/IP keyboard cleanup failed", error, nameof(UsbIpKeyboard));
        }
        finally
        {
            ClearHeldStateLocked();
            context?.Dispose();
        }
    }
}
