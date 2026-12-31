// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;
using RemoteBuddy.Core.Protocols;
using Xunit;

namespace RemoteBuddy.Tests;

public class OnnVoiceRemoteTests
{
    private const RemoteModelType Model = RemoteModelType.OnnVoiceRemote;
    private static readonly IRemoteDefinition Remote = RemoteCatalog.Get(Model);

    [Fact]
    public void CandidateNamesAndHardwareIdentityAreBounded()
    {
        Assert.Equal(Model, RemoteCatalog.DetectModelTypeByName(" TV BLE Remote "));
        Assert.Equal(Model, RemoteCatalog.DetectModelTypeByName("ONN-Voice_Remote"));
        Assert.False(Remote.MatchesBluetoothName("other TV BLE Remote"));
        Assert.Equal(Model, RemoteCatalog.InferModelTypeFromHid(0x1D5A, 0xC081, null));
        Assert.True(Remote.MatchesPnpId(0x1D5A, 0xC081));
        Assert.False(Remote.MatchesPnpId(0x1D5A, 0xC082));
        Assert.False(Remote.MatchesPnpId(0x18D1, 0xC081));
        Assert.False(RemoteCatalog.IsKnownHidRemote(0x1D5A, 0xC082, null));
        Assert.False(RemoteCatalog.IsKnownHidRemote(0, 0, "VID_1D5A&PID_C082"));
        Assert.True(RemoteCatalog.IsKnownHidRemote(0, 0, "VID&00021D5A&PID&C081"));
        Assert.False(new RemoteDevice { ModelType = Model }.IsXiaomi);
    }

    [Fact]
    public void ConsumerReportMatchesMappingsCanvasAndBackup()
    {
        byte[] usages = [0x30, 0xBB, 0x2A, 0x96, 0x41, 0x42, 0x43, 0x44, 0x45, 0x24, 0x23,
            0x8D, 0x80, 0x81, 0xE2, 0x9C, 0x9D, 0x77, 0x78, 0x79, 0x7A];
        var buttons = new HashSet<RemoteButton>();
        foreach (byte low in usages)
        {
            byte high = low switch { 0xBB => 1, 0x2A or 0x24 or 0x23 => 2, _ => 0 };
            var button = Assert.Single(Remote.DecodeHidReport([1, low, high, 0]).Buttons);
            Assert.Equal(button, Assert.Single(Remote.DecodeHidReport([low, high, 0]).Buttons));
            Assert.Equal(button, Assert.Single(Remote.DecodeHidReport([low, high]).Buttons));
            Assert.True(buttons.Add(button));
            Assert.True(BackupButtonKeys.TryFromV1Key(BackupButtonKeys.ToV1Key(button), out var restored));
            Assert.Equal(button, restored);
        }
        Assert.True(buttons.SetEquals(Remote.CreateDefaultMappings().Select(m => m.Button)));
        Assert.True(buttons.SetEquals(BackupButtonKeys.GetMappingButtons(Model)));
        Assert.True(RemoteBackupModel.TryFromBackupModelId("onn_voice_remote", out var model));
        Assert.Equal(Model, model);
        Assert.Equal("channel_up", BackupButtonKeys.ToV1Key(RemoteButton.ChannelUp));
        Assert.Equal(RemoteButton.VolumeUp, Assert.Single(Remote.DecodeHidReport([1, 0xE9, 0, 0]).Buttons));
        Assert.Equal(RemoteButton.VolumeDown, Assert.Single(Remote.DecodeHidReport([1, 0xEA, 0, 0]).Buttons));
    }

    [Fact]
    public void BasicVoiceUsesSharedAtvvCodecAndVersionedCommands()
    {
        var caps = Assert.IsType<ATVVCapabilities>(ATVVProtocol.ParseCapabilities([0x0B, 0, 4, 0, 1, 0, 0x86, 0, 0x14]));
        Assert.True(ATVVProtocol.AcceptsCapabilities(caps, Model));
        Assert.False(ATVVProtocol.AcceptsCapabilities(caps));
        Assert.False(ATVVProtocol.AcceptsCapabilities(caps with { ReportedFrameSize = 120 }, Model));
        Assert.True(ATVVProtocol.AcceptsCapabilities(caps with { Version = 0x0100 }, Model));
        Assert.Equal(8000.0, caps.SampleRate);
        Assert.Equal(ATVVFrameFormat.InBandSixByteHeader, caps.FrameFormat);
        Assert.True(ATVVProtocol.ParseAudioStart([4], out _, out byte codec, out _, caps.SelectedCodec));
        Assert.Equal(new byte[] { 0x0C, 0, 1 }, ATVVProtocol.BuildMicrophoneOpen(caps.Version, codec));
        Assert.Equal(new byte[] { 0x0D }, ATVVProtocol.BuildMicrophoneClose(0, caps.Version));
        Assert.True(Remote.Capabilities.StopsOnSecondPressAudioStart);
    }

    [Fact]
    public void VoiceReplacesHeldButtonAndNonConsumerPacketsDoNotReleaseIt()
    {
        var voice = Remote.DecodeHidReport([1, 0x21, 2, 0]);
        Assert.True(voice.VoiceHoldPressed);
        Assert.Empty(voice.Buttons);
        Assert.True(Remote.IsSpecialVoiceSearchHidReport([0x21, 2, 0]));
        var released = Remote.DecodeHidReport([1, 0, 0, 0]);
        Assert.True(released.Recognized);
        Assert.False(released.VoiceHoldPressed);
        Assert.Empty(released.Buttons);
        Assert.False(Remote.DecodeHidReport([2, 0x42, 0, 0]).Recognized);
        Assert.False(Remote.DecodeHidReport([3, 0, 0, 0]).Recognized);
        Assert.False(Remote.DecodeHidReport([1, 0xFF, 0xFF, 0]).Recognized);
    }
}
