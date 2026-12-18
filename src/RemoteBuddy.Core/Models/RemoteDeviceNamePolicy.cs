// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Text;
using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.Core.Models;

public static class RemoteDeviceNamePolicy
{
    public const int MaximumAliasLength = 40;

    private static bool IsStrippedInvisibleCharacter(char c) =>
        (char.IsControl(c) && !char.IsWhiteSpace(c)) ||
        c is '\u00AD' or '\u034F' or '\u061C'
            or '\u200B' or '\u200C'
            or '\u200E' or '\u200F'
            or (>= '\u202A' and <= '\u202E')
            or (>= '\u2060' and <= '\u2064')
            or (>= '\u2066' and <= '\u2069')
            or '\uFEFF';

    private static bool IsJoinerOrVariationSelector(char c) =>
        c is '\u200D' or '\uFE0E' or '\uFE0F';

    public static string NormalizeWhitespace(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        List<string> parts = [];
        var current = new StringBuilder();
        foreach (char c in raw)
        {
            if (char.IsWhiteSpace(c))
            {
                if (current.Length > 0)
                {
                    parts.Add(current.ToString());
                    current.Clear();
                }
            }
            else if (!IsStrippedInvisibleCharacter(c))
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            parts.Add(current.ToString());
        }

        if (parts.Count == 0)
        {
            return string.Empty;
        }

        string joined = string.Join(" ", parts);
        foreach (char c in joined)
        {
            if (!char.IsWhiteSpace(c) && !IsJoinerOrVariationSelector(c))
            {
                return joined;
            }
        }

        return string.Empty;
    }

    public static int GetAliasCharacterCount(string? raw)
    {
        string normalized = NormalizeWhitespace(raw);
        return normalized.Length == 0 ? 0 : new StringInfo(normalized).LengthInTextElements;
    }

    public static string? NormalizeAlias(string? raw)
    {
        string normalized = NormalizeWhitespace(raw);
        if (normalized.Length == 0)
        {
            return null;
        }

        var info = new StringInfo(normalized);
        if (info.LengthInTextElements <= MaximumAliasLength)
        {
            return normalized;
        }

        string truncated = info.SubstringByTextElements(0, MaximumAliasLength).Trim();
        return truncated.Length == 0 ? null : truncated;
    }

    public static string ResolveDefaultDisplayName(string? systemName, string? modelDisplayName)
    {
        if (!string.IsNullOrWhiteSpace(systemName))
        {
            return systemName.Trim();
        }

        if (!string.IsNullOrWhiteSpace(modelDisplayName))
        {
            return modelDisplayName.Trim();
        }

        return AppLocalization.Get("Devices_UnknownName");
    }

    public static string PreferredDisplayName(string? customName, string? systemName, string? modelDisplayName) =>
        NormalizeAlias(customName) ?? ResolveDefaultDisplayName(systemName, modelDisplayName);

    public static List<T> PrioritizeConnected<T>(IEnumerable<T> items, Func<T, bool> isConnected)
    {
        List<T> connected = [];
        List<T> disconnected = [];
        foreach (var item in items)
        {
            if (isConnected(item))
            {
                connected.Add(item);
            }
            else
            {
                disconnected.Add(item);
            }
        }

        connected.AddRange(disconnected);
        return connected;
    }
}
