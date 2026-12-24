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
/// <param name="ManagedKeyboardUsages">
/// Optional allowlist of HID keyboard usages (Usage Page 0x07) that remain managed on 8/9-byte
/// keyboard reports. When non-empty, all other keyboard usages (e.g. T1's rear QWERTY keyboard,
/// OK, and arrow keys) are treated as non-managed and left untouched for native Windows handling.
/// </param>
public sealed record HidHookNonManagedSpec(
    IReadOnlyList<byte> CopyReportIds,
    IReadOnlyList<int> HogpReportLengths,
    IReadOnlyList<byte>? HogpExcludedFirstBytes = null,
    IReadOnlyList<byte>? ManagedKeyboardUsages = null)
{
    public static readonly HidHookNonManagedSpec Empty = new([], []);

    public bool IsEmpty =>
        CopyReportIds.Count == 0 &&
        HogpReportLengths.Count == 0 &&
        (ManagedKeyboardUsages is null || ManagedKeyboardUsages.Count == 0);

    /// <summary>
    /// Deterministic signature used to detect policy changes without relying on collection identity.
    /// </summary>
    public string Signature => ManagedKeyboardUsages is { Count: > 0 }
        ? $"{string.Join(",", CopyReportIds)}|{string.Join(",", HogpReportLengths)}|{string.Join(",", HogpExcludedFirstBytes ?? [])}|{string.Join(",", ManagedKeyboardUsages)}"
        : $"{string.Join(",", CopyReportIds)}|{string.Join(",", HogpReportLengths)}|{string.Join(",", HogpExcludedFirstBytes ?? [])}";
}
