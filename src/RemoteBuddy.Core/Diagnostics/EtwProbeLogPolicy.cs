// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

namespace RemoteBuddy.Core.Diagnostics;

/// <summary>
/// Severity policy for the ETW GATT source-binding probe.
/// </summary>
/// <remarks>
/// The 4s/12s "probe unbound" checkpoint fires while a remote is still being paired or is
/// simply idle. In that window <c>_sawPacketEvent</c> is already true because Windows emits
/// HCI/ACL connection events, but there is no button traffic (non402 == 0). Logging that as
/// WARN drowned out genuine errors in the runtime log.
///
/// A WARN is only warranted when the probe saw evidence of real BthPort activity beyond the
/// 402 packet events (non402 &gt; 0) yet the source is still unbound — the genuinely silent
/// stream case. That case is also independently escalated by the MainViewModel watchdog,
/// which performs recovery. Everything else stays at INFO with full diagnostic detail.
/// </remarks>
public static class EtwProbeLogPolicy
{
    /// <summary>
    /// Returns true only when an unbound probe should be escalated to WARN.
    /// </summary>
    /// <param name="non402EventCount">Count of BthPort events other than the 402 packet event.</param>
    public static bool ShouldEscalateUnboundProbe(long non402EventCount) => non402EventCount > 0;
}
