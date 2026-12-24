// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Remotes;

public readonly record struct RemoteHidDecodeResult(
    bool Recognized,
    List<RemoteButton> Buttons,
    bool VoiceHoldPressed = false);

/// <summary>
/// HID report classes that are non-managed by a remote definition and therefore stay
/// untouched in the WUDFHost Hook so Windows keeps its native handling.
/// All managed reports from the target are zeroed in WUDFHost and dispatched to the app,
/// which is the sole sender of mapped keys and direct-passthrough keys.
/// </summary>
/// <param name="HogpExcludedFirstBytes">
/// Leading report IDs that must remain managed even when their HOGP report length matches
/// a non-managed length (e.g. 5-byte Consumer Control reports share the air mouse's 5-byte length).
/// </param>
public sealed record HidHookNonManagedSpec(
    IReadOnlyList<byte> CopyReportIds,
    IReadOnlyList<int> HogpReportLengths,
    IReadOnlyList<byte>? HogpExcludedFirstBytes = null)
{
    public static readonly HidHookNonManagedSpec Empty = new([], []);

    public bool IsEmpty => CopyReportIds.Count == 0 && HogpReportLengths.Count == 0;

    /// <summary>
    /// Deterministic signature used to detect policy changes without relying on collection identity.
    /// </summary>
    public string Signature => $"{string.Join(",", CopyReportIds)}|{string.Join(",", HogpReportLengths)}|{string.Join(",", HogpExcludedFirstBytes ?? [])}";
}
