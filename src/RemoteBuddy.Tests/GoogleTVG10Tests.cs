// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;
using RemoteBuddy.Core.Remotes;
using RemoteBuddy.Core.Remotes.GoogleTVG10;
using Xunit;

namespace RemoteBuddy.Tests;

public class GoogleTVG10Tests
{
    private const RemoteModelType Model = RemoteModelType.GoogleTVG10;
    private static readonly IRemoteDefinition Remote = RemoteCatalog.Get(Model);

    [Fact]
    public void CandidateNamesAndHardwareIdentityAreBoundedAndDisjointFromG10S()
    {
        Assert.Equal(Model, RemoteCatalog.DetectModelTypeByName(" B21 "));
        Assert.Equal(Model, RemoteCatalog.DetectModelTypeByName("Google TV G10"));
        Assert.Equal(Model, RemoteCatalog.DetectModelTypeByName("Google G10"));
        Assert.Equal(Model, RemoteCatalog.DetectModelTypeByName("Google-TV_G10 Remote"));
        Assert.Equal(Model, RemoteCatalog.DetectModelTypeByName("ONN-Voice_Remote"));
        Assert.False(Remote.MatchesBluetoothName("TV BLE Remote"));
        Assert.False(Remote.MatchesBluetoothName("other B21"));

        Assert.False(G10SProBTProtocol.IsCandidate("B21"));
        Assert.False(G10SProBTProtocol.IsCandidate("Google TV G10"));
        Assert.False(G10SProBTProtocol.IsCandidate("Google G10"));
        Assert.False(G10SProBTProtocol.IsCandidate("Google TV G10 Remote"));
        Assert.True(G10SProBTProtocol.IsCandidate("G10_REMOTE"));

        Assert.Equal(Model, RemoteCatalog.InferModelTypeFromHid(0x0957, 0x0006, null));
        Assert.True(Remote.MatchesPnpId(0x0957, 0x0006));
        Assert.False(Remote.MatchesPnpId(0x0957, 0x0007));
        Assert.False(Remote.MatchesPnpId(0x1D5A, 0xC081));
        Assert.Equal(Model, RemoteCatalog.RefineModelTypeFromHardware(
            RemoteModelType.Unknown,
            new RemoteDeviceInformation(0x1234, PnpId: (0x0957, 0x0006))));
        Assert.False(RemoteCatalog.IsKnownHidRemote(0x0957, 0x0007, null));
        Assert.False(RemoteCatalog.IsKnownHidRemote(0, 0, "VID_0957&PID_0007"));
        Assert.True(RemoteCatalog.IsKnownHidRemote(0, 0, "VID&00020957&PID&0006"));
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
        Assert.Contains(RemoteButton.PrimeVideo, buttons);
        Assert.Contains(RemoteButton.GooglePlay, buttons);
        Assert.True(buttons.SetEquals(Remote.CreateDefaultMappings().Select(m => m.Button)));
        Assert.True(buttons.SetEquals(BackupButtonKeys.GetMappingButtons(Model)));
        Assert.Equal("google_tv_g10", RemoteBackupModel.ToBackupModelId(Model));
        Assert.Equal("Google-TV-G10", RemoteBackupModel.ToBackupShortName(Model));
        Assert.True(RemoteBackupModel.TryFromBackupModelId("google_tv_g10", out var model));
        Assert.Equal(Model, model);
        Assert.False(RemoteBackupModel.TryFromBackupModelId("onn_voice_remote", out _));
        Assert.Equal("prime_video", BackupButtonKeys.ToV1Key(RemoteButton.PrimeVideo));
        Assert.Equal("google_play", BackupButtonKeys.ToV1Key(RemoteButton.GooglePlay));
        Assert.Equal("channel_up", BackupButtonKeys.ToV1Key(RemoteButton.ChannelUp));
        Assert.Equal(RemoteButton.VolumeUp, Assert.Single(Remote.DecodeHidReport([1, 0xE9, 0, 0]).Buttons));
        Assert.Equal(RemoteButton.VolumeDown, Assert.Single(Remote.DecodeHidReport([1, 0xEA, 0, 0]).Buttons));
    }

    [Fact]
    public void Report2VolumeQuirkDecodesOnlyVolumePayloadsAndReleases()
    {
        var volUp = Remote.DecodeHidReport([2, 0x80, 0, 0]);
        Assert.True(volUp.Recognized);
        Assert.Equal([RemoteButton.VolumeUp], volUp.Buttons);

        var volDown = Remote.DecodeHidReport([2, 0x81, 0, 0]);
        Assert.True(volDown.Recognized);
        Assert.Equal([RemoteButton.VolumeDown], volDown.Buttons);

        var release = Remote.DecodeHidReport([2, 0, 0, 0]);
        Assert.True(release.Recognized);
        Assert.Empty(release.Buttons);

        Assert.True(GoogleTVG10Definition.IsReport2VolumeQuirk([2, 0x80, 0, 0], out _));
        Assert.False(GoogleTVG10Definition.IsReport2VolumeQuirk([2, 0x42, 0, 0], out _));
        Assert.False(Remote.DecodeHidReport([2, 0x42, 0, 0]).Recognized);
        Assert.False(Remote.DecodeHidReport([3, 0, 0, 0]).Recognized);
        Assert.False(Remote.DecodeHidReport([1, 0xFF, 0xFF, 0]).Recognized);
    }

    [Fact]
    public void AtvvV10RawAdpcmAndCapabilitiesMatchG10Capabilities()
    {
        var caps8k = Assert.IsType<ATVVCapabilities>(ATVVProtocol.ParseCapabilities([0x0B, 0x01, 0x00, 0x01, 0x03, 0x00, 0x14, 0x00, 0x14]));
        Assert.True(ATVVProtocol.AcceptsCapabilities(caps8k, Model));
        Assert.Equal(8000.0, caps8k.SampleRate);
        Assert.Equal(20, caps8k.FrameSize);
        Assert.Equal(ATVVFrameFormat.RawAdpcm, caps8k.FrameFormat);

        var caps16k = caps8k with { Codecs = 0x02, SelectedCodec = 0x02, SampleRate = 16000.0 };
        Assert.True(ATVVProtocol.AcceptsCapabilities(caps16k, Model));

        var capsV04 = Assert.IsType<ATVVCapabilities>(ATVVProtocol.ParseCapabilities([0x0B, 0, 4, 0, 1, 0, 0x86, 0, 0x14]));
        Assert.False(ATVVProtocol.AcceptsCapabilities(capsV04, Model));

        Assert.True(Remote.Capabilities.SupportsSmartToggleVoiceMode);
        Assert.True(Remote.Capabilities.SupportsAtvvMicExtendKeepalive);
        Assert.True(Remote.Capabilities.RequiresAudioDcBlocker);
        Assert.False(Remote.Capabilities.StopsOnSecondPressAudioStart);
        Assert.False(Remote.Capabilities.SupportsHidVoiceSearchFallback);
        Assert.False(Remote.Capabilities.SuppressesAcSearchKey);
    }

    [Fact]
    public void AcSearchIsNotTreatedAsSpecialVoiceSearchReport()
    {
        Assert.False(Remote.IsSpecialVoiceSearchHidReport([1, 0x21, 2, 0]));
        Assert.False(Remote.IsSpecialVoiceSearchHidReport([0x21, 2, 0]));
        var decoded = Remote.DecodeHidReport([1, 0x21, 2, 0]);
        Assert.False(decoded.Recognized);
        Assert.False(decoded.VoiceHoldPressed);
        Assert.Empty(decoded.Buttons);
    }
}
