// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Diagnostics;
using Xunit;

namespace RemoteBuddy.Tests;

public class EtwProbeLogPolicyTests
{
    [Theory]
    [InlineData(0, false)]   // idle/pairing: only 402 connection events, no button traffic
    [InlineData(1, true)]    // real BthPort activity beyond 402 packet events
    [InlineData(5, true)]
    public void ShouldEscalateUnboundProbe_OnlyWithNon402Activity(long non402Events, bool expected)
    {
        Assert.Equal(expected, EtwProbeLogPolicy.ShouldEscalateUnboundProbe(non402Events));
    }

    [Fact]
    public void ShouldEscalateUnboundProbe_NegativeCountDoesNotEscalate()
    {
        Assert.False(EtwProbeLogPolicy.ShouldEscalateUnboundProbe(-1));
    }
}
