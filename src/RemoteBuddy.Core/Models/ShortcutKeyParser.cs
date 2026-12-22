// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

namespace RemoteBuddy.Core.Models;

/// <summary>
/// Platform-independent parser and validator for Windows shortcut strings
/// (e.g. "Ctrl+M", "Ctrl+Shift+D", "RAlt", "F5").
/// </summary>
public static class ShortcutKeyParser
{
    private const ushort VK_LCONTROL = 0xA2;
    private const ushort VK_RCONTROL = 0xA3;
    private const ushort VK_LSHIFT = 0xA0;
    private const ushort VK_RSHIFT = 0xA1;
    private const ushort VK_LMENU = 0xA4;
    private const ushort VK_RMENU = 0xA5;
    private const ushort VK_LWIN = 0x5B;
    private const ushort VK_RWIN = 0x5C;
    private const ushort VK_BACK = 0x08;
    private const ushort VK_TAB = 0x09;
    private const ushort VK_RETURN = 0x0D;
    private const ushort VK_ESCAPE = 0x1B;
    private const ushort VK_SPACE = 0x20;
    private const ushort VK_PRIOR = 0x21;
    private const ushort VK_NEXT = 0x22;
    private const ushort VK_END = 0x23;
    private const ushort VK_HOME = 0x24;
    private const ushort VK_LEFT = 0x25;
    private const ushort VK_UP = 0x26;
    private const ushort VK_RIGHT = 0x27;
    private const ushort VK_DOWN = 0x28;
    private const ushort VK_INSERT = 0x2D;
    private const ushort VK_DELETE = 0x2E;
    private const ushort VK_APPS = 0x5D;
    private const ushort VK_F1 = 0x70;

    public static bool TryParse(string? shortcut, out List<ushort> modifiers, out ushort mainKey)
    {
        modifiers = new List<ushort>();
        mainKey = 0;
        if (string.IsNullOrWhiteSpace(shortcut)) return false;

        string[] parts = shortcut.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var p in parts)
        {
            string upper = p.ToUpperInvariant();
            if (upper is "CTRL" or "CONTROL" or "LCTRL" or "LEFTCTRL" or "LEFTCONTROL") modifiers.Add(VK_LCONTROL);
            else if (upper is "RCTRL" or "RIGHTCTRL" or "RIGHTCONTROL") modifiers.Add(VK_RCONTROL);
            else if (upper is "SHIFT" or "LSHIFT" or "LEFTSHIFT") modifiers.Add(VK_LSHIFT);
            else if (upper is "RSHIFT" or "RIGHTSHIFT") modifiers.Add(VK_RSHIFT);
            else if (upper is "ALT" or "LALT" or "LEFTALT") modifiers.Add(VK_LMENU);
            else if (upper is "RALT" or "RIGHTALT") modifiers.Add(VK_RMENU);
            else if (upper is "WIN" or "WINDOWS" or "LWIN" or "LEFTWIN") modifiers.Add(VK_LWIN);
            else if (upper is "RWIN" or "RIGHTWIN") modifiers.Add(VK_RWIN);
            else
            {
                ushort parsedKey;
                if (upper is "ENTER" or "RETURN") parsedKey = VK_RETURN;
                else if (upper is "ESC" or "ESCAPE") parsedKey = VK_ESCAPE;
                else if (upper == "TAB") parsedKey = VK_TAB;
                else if (upper == "SPACE") parsedKey = VK_SPACE;
                else if (upper is "BACK" or "BACKSPACE") parsedKey = VK_BACK;
                else if (upper is "DEL" or "DELETE") parsedKey = VK_DELETE;
                else if (upper == "UP") parsedKey = VK_UP;
                else if (upper == "DOWN") parsedKey = VK_DOWN;
                else if (upper == "LEFT") parsedKey = VK_LEFT;
                else if (upper == "RIGHT") parsedKey = VK_RIGHT;
                else if (upper == "HOME") parsedKey = VK_HOME;
                else if (upper == "END") parsedKey = VK_END;
                else if (upper is "PAGEUP" or "PGUP") parsedKey = VK_PRIOR;
                else if (upper is "PAGEDOWN" or "PGDN") parsedKey = VK_NEXT;
                else if (upper is "INSERT" or "INS") parsedKey = VK_INSERT;
                else if (upper is "APPS" or "MENU") parsedKey = VK_APPS;
                else if (upper is "," or "OEMCOMMA" or "COMMA") parsedKey = 0xBC;
                else if (upper is "." or "OEMPERIOD" or "PERIOD") parsedKey = 0xBE;
                else if (upper is "/" or "OEMQUESTION" or "OEM2" or "SLASH" or "QUESTION") parsedKey = 0xBF;
                else if (upper is "[" or "OEMOPENBRACKETS" or "OEM4" or "OPENBRACKETS") parsedKey = 0xDB;
                else if (upper is "]" or "OEMCLOSEBRACKETS" or "OEM6" or "CLOSEBRACKETS") parsedKey = 0xDD;
                else if (upper is ";" or "OEMSEMICOLON" or "OEM1" or "SEMICOLON") parsedKey = 0xBA;
                else if (upper is "'" or "OEMQUOTES" or "OEM7" or "QUOTES" or "APOSTROPHE") parsedKey = 0xDE;
                else if (upper is "-" or "OEMMINUS" or "MINUS") parsedKey = 0xBD;
                else if (upper is "=" or "OEMPLUS" or "EQUALS" or "PLUS") parsedKey = 0xBB;
                else if (upper is "\\" or "OEMPIPE" or "OEM5" or "PIPE" or "BACKSLASH") parsedKey = 0xDC;
                else if (upper is "`" or "OEMTILDE" or "OEM3" or "TILDE" or "GRAVE") parsedKey = 0xC0;
                else if (upper.StartsWith('F') && int.TryParse(upper[1..], out int fNum) && fNum >= 1 && fNum <= 24)
                {
                    parsedKey = (ushort)(VK_F1 + (fNum - 1));
                }
                else if (upper.Length == 1 && upper[0] >= 'A' && upper[0] <= 'Z') parsedKey = upper[0];
                else if (upper.Length == 1 && upper[0] >= '0' && upper[0] <= '9') parsedKey = upper[0];
                else return false;

                if (mainKey != 0) return false; // Duplicate main key is invalid
                mainKey = parsedKey;
            }
        }

        return mainKey != 0 || modifiers.Count > 0;
    }

    public static bool IsValid(string? shortcut) => TryParse(shortcut, out _, out _);

    public static bool AreEquivalent(string? first, string? second) =>
        first != null && second != null &&
        TryParse(first, out var firstModifiers, out ushort firstKey) &&
        TryParse(second, out var secondModifiers, out ushort secondKey) &&
        firstKey == secondKey && firstModifiers.ToHashSet().SetEquals(secondModifiers);
}
