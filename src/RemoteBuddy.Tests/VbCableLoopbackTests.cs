// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using NAudio.CoreAudioApi;
using RemoteBuddy.Platform.Windows.Audio;
using Xunit;

namespace RemoteBuddy.Tests;

public class VbCableLoopbackTests
{
    [Fact]
    public void EndpointResolutionUsesAdapterIdentityAndSelectsOneCompletePair()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var (input, output) = VirtualAudioAuditor.SelectCableEndpoints(
            [
                new("a-render", "VB-Audio Virtual Cable", first, DeviceState.Active),
                new("b-renamed", "VB-Audio Virtual Cable", second, DeviceState.Active),
                new("unrelated", "CABLE Input", second, DeviceState.Active)
            ],
            [
                new("a-disabled", "VB-Audio Virtual Cable", first, DeviceState.Disabled),
                new("b-renamed-output", "VB-Audio Virtual Cable", second, DeviceState.Active)
            ]);

        Assert.Equal("b-renamed", input?.Id);
        Assert.Equal("b-renamed-output", output?.Id);
    }

    [Fact]
    public void EndpointResolutionDoesNotCrossPairMismatchedOrAmbiguousEndpoints()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        VirtualAudioAuditor.CableEndpoint render = new("render", "VB-Audio Virtual Cable", first, DeviceState.Active);
        VirtualAudioAuditor.CableEndpoint capture = new("capture", "VB-Audio Virtual Cable", second, DeviceState.Active);

        Assert.Null(VirtualAudioAuditor.SelectCableEndpoints([render], [capture]).Output);
        Assert.Null(VirtualAudioAuditor.SelectCableEndpoints(
            [render], [capture with { ContainerId = null }, capture with { Id = "another", ContainerId = null }]).Output);
        Assert.Equal(DeviceState.Disabled, VirtualAudioAuditor.SelectCableEndpoints(
            [render], [capture with { ContainerId = first, State = DeviceState.Disabled }]).Output?.State);
        Assert.Equal("capture", VirtualAudioAuditor.SelectCableEndpoints(
            [render with { ContainerId = null }], [capture with { ContainerId = null }]).Output?.Id);
    }

    [Theory]
    [InlineData(DeviceState.Active, true, "CABLE Input (VB-Audio Virtual Cable)")]
    [InlineData(DeviceState.Disabled, true, "CABLE Input (VB-Audio Virtual Cable)")]
    [InlineData(DeviceState.Active, false, "CABLE Input (VB-Audio Virtual Cable)")]
    [InlineData(DeviceState.Active, true, "Renamed playback endpoint")]
    public void EndpointResolution_PairsPack46CableWithItsStandardRender(
        DeviceState auxiliaryState, bool hasContainerId, string renderName)
    {
        Guid? containerId = hasContainerId ? Guid.Parse("00000000-0000-0000-ffff-ffffffffffff") : null;
        const string adapter = "VB-Audio Virtual Cable";
        VirtualAudioAuditor.CableEndpoint auxiliary = new("a-16ch", adapter, containerId, auxiliaryState,
            "CABLE In 16ch (VB-Audio Virtual Cable)");
        VirtualAudioAuditor.CableEndpoint render = new("b-render", adapter, containerId, DeviceState.Active, renderName);
        VirtualAudioAuditor.CableEndpoint capture = new("capture", adapter, containerId, DeviceState.Active,
            "CABLE Output (VB-Audio Virtual Cable)");

        var pair = VirtualAudioAuditor.SelectCableEndpoints([auxiliary, render], [capture]);
        Assert.Equal(render, pair.Input);
        Assert.Equal(capture, pair.Output);

        var unavailable = VirtualAudioAuditor.SelectCableEndpoints(
            [auxiliary, render with { State = DeviceState.Disabled }], [capture]);
        Assert.Null(unavailable.Input);
        Assert.Null(unavailable.Output);
    }

    [Fact]
    public void EndpointResolution_PrefersNamedRenderOfSameContainerWhenAuxiliaryWasRenamed()
    {
        var container = Guid.NewGuid();
        const string adapter = "VB-Audio Virtual Cable";
        VirtualAudioAuditor.CableEndpoint auxiliary = new("a-16ch", adapter, container, DeviceState.Active, "Speaker");
        VirtualAudioAuditor.CableEndpoint render = new("b-render", adapter, container, DeviceState.Active,
            "CABLE Input (VB-Audio Virtual Cable)");
        VirtualAudioAuditor.CableEndpoint capture = new("capture", adapter, container, DeviceState.Active);

        var pair = VirtualAudioAuditor.SelectCableEndpoints([auxiliary, render], [capture]);
        Assert.Equal(render, pair.Input);
        Assert.Equal(capture, pair.Output);

        var disabled = VirtualAudioAuditor.SelectCableEndpoints(
            [auxiliary, render with { State = DeviceState.Disabled }], [capture]);
        Assert.Null(disabled.Input);
        Assert.Null(disabled.Output);

        var ambiguous = VirtualAudioAuditor.SelectCableEndpoints(
            [auxiliary, render with { FriendlyName = "Renamed playback endpoint" }], [capture]);
        Assert.Null(ambiguous.Output);

        var mismatched = VirtualAudioAuditor.SelectCableEndpoints([auxiliary, render],
            [capture with { ContainerId = Guid.NewGuid() }]);
        Assert.Null(mismatched.Output);
    }

    [Fact]
    public void CorrelationFindsDelayedAndAttenuatedTestTone()
    {
        short[] tone = VbCableLoopbackProbe.CreateTestTone();
        var captured = new short[12000];
        var noise = new Random(100);
        for (int i = 0; i < captured.Length; i++)
        {
            captured[i] = (short)noise.Next(-32, 33);
        }
        for (int i = 0; i < tone.Length; i++)
        {
            captured[2891 + i] += (short)(tone[i] / 4);
        }

        Assert.InRange(VbCableLoopbackProbe.FindCorrelation(tone, captured), 0.95, 1.001);
    }

    [Fact]
    public void CorrelationRejectsSilenceAndUnrelatedAudio()
    {
        short[] tone = VbCableLoopbackProbe.CreateTestTone();
        var captured = new short[12000];
        Assert.Equal(0, VbCableLoopbackProbe.FindCorrelation(tone, captured));

        for (int i = 0; i < captured.Length; i++)
        {
            captured[i] = (short)(10000 * Math.Sin(2 * Math.PI * 800 * i / 16000));
        }

        Assert.InRange(VbCableLoopbackProbe.FindCorrelation(tone, captured), 0, 0.5);
        Assert.Equal(0, VbCableLoopbackProbe.FindCorrelation(tone, captured.AsSpan(0, tone.Length - 1)));
    }

    [Fact]
    public async Task ProbeDefersWhileVoicePlaybackOwnsTheCable()
    {
        VbCableLoopbackProbe.BeginVoicePlayback();
        try
        {
            Assert.Equal(CableLoopbackResult.VoiceBusy, await VbCableLoopbackProbe.RunAsync());
        }
        finally
        {
            VbCableLoopbackProbe.EndVoicePlayback();
        }
    }
}
