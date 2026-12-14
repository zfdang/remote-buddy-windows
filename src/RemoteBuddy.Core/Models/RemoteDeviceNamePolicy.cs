// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.Core.Models;

public static class RemoteDeviceNamePolicy
{
    public const int MaximumAliasLength = 40;

    public static string NormalizeWhitespace(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        List<string> parts = [];
        int segmentStart = -1;
        for (int i = 0; i < raw.Length; i++)
        {
            if (char.IsWhiteSpace(raw[i]))
            {
                if (segmentStart >= 0)
                {
                    parts.Add(raw[segmentStart..i]);
                    segmentStart = -1;
                }
            }
            else if (segmentStart < 0)
            {
                segmentStart = i;
            }
        }

        if (segmentStart >= 0)
        {
            parts.Add(raw[segmentStart..]);
        }

        return string.Join(" ", parts);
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
}
