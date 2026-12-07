// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;
using RemoteBuddy.Core.Remotes;
using Xunit;

namespace RemoteBuddy.Tests;

public class ZTKAIR57ProtocolTests
{
    [Theory]
    [InlineData(0x01, RemoteButton.Up)]
    [InlineData(0x02, RemoteButton.Down)]
    [InlineData(0x03, RemoteButton.Left)]
    [InlineData(0x04, RemoteButton.Right)]
    [InlineData(0x05, RemoteButton.Ok)]
    [InlineData(0x06, RemoteButton.Back)]
    [InlineData(0x07, RemoteButton.Home)]
    [InlineData(0x09, RemoteButton.Mute)]
    [InlineData(0x0A, RemoteButton.YouTube)]
    [InlineData(0x0B, RemoteButton.Netflix)]
    [InlineData(0x0C, RemoteButton.Power)]
    [InlineData(0x0D, RemoteButton.Input)]
    public void DecodesAllTwelveCompactReport2Buttons(byte code, RemoteButton expected)
    {
        // Report-ID-prefixed [0x02, code, 0x00] as seen in the BLE log.
        Assert.True(ZTKAIR57Protocol.TryDecodeEtwPayload([0x02, code, 0x00], out var button, out bool isDown));
        Assert.True(isDown);
        Assert.Equal(expected, button);

        // Bare 2-byte [code, 0x00].
        Assert.True(ZTKAIR57Protocol.TryDecodeEtwPayload([code, 0x00], out button, out isDown));
        Assert.True(isDown);
        Assert.Equal(expected, button);
    }

    [Fact]
    public void ReleasesAndUnassignedCodesAreHandled()
    {
        // Universal release (both 2-byte and 3-byte forms): decoded as release, not a button.
        Assert.True(ZTKAIR57Protocol.TryDecodeEtwPayload([0x00, 0x00], out _, out bool isDown));
        Assert.False(isDown);
        Assert.True(ZTKAIR57Protocol.TryDecodeEtwPayload([0x02, 0x00, 0x00], out _, out isDown));
        Assert.False(isDown);

        // Gaps 0x08 / 0x0E and standard consumer usage 0x0042 are rejected.
        Assert.False(ZTKAIR57Protocol.TryDecodeEtwPayload([0x08, 0x00], out _, out _));
        Assert.False(ZTKAIR57Protocol.TryDecodeEtwPayload([0x0E, 0x00], out _, out _));
        Assert.False(ZTKAIR57Protocol.TryDecodeEtwPayload([0x42, 0x00], out _, out _));
    }

    [Theory]
    [InlineData(0x01, RemoteButton.VolumeUp)]
    [InlineData(0x02, RemoteButton.VolumeDown)]
    public void DecodesSixByteVolumeReport(byte code, RemoteButton expected)
    {
        // Report ID 1 prefixed with a 6-byte volume payload.
        byte[] report = [0x01, code, 0x00, 0x00, 0x00, 0x00];
        var buttons = ZTKAIR57Protocol.TryDecodeReport(report);
        Assert.NotNull(buttons);
        Assert.Contains(expected, buttons);

        // All-zero 6-byte payload is a release (empty list).
        byte[] release = [0x01, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.Empty(ZTKAIR57Protocol.TryDecodeReport(release)!);
    }

    [Fact]
    public void DisModelNumberIdentifiesZTKAAndRefinesFromGy3le()
    {
        Assert.True(ZTKAIR57Protocol.IsMatchingModelNumber("ZTKA-IR57"));
        Assert.True(ZTKAIR57Protocol.IsMatchingModelNumber(" ztka-ir57 \n"));
        Assert.True(ZTKAIR57Protocol.IsMatchingModelNumber("ZTKA-IR57\0"));
        Assert.False(ZTKAIR57Protocol.IsMatchingModelNumber("GY3LE"));
        Assert.False(ZTKAIR57Protocol.IsMatchingModelNumber(null));

        // 18D1:9451 initially resolves to GY3LE by PnP, then DIS refines to ZTKA.
        Assert.Equal(RemoteModelType.GoogleGY3LE,
            G9N9NProtocol.IdentifyModelFromPnp(G9N9NProtocol.VendorId, G9N9NProtocol.GoogleStreamerProductId));
        Assert.Equal(RemoteModelType.GoogleZTKAIR57,
            G9N9NProtocol.IdentifyModelFromDisModelNumber("ZTKA-IR57"));

        var info = new RemoteDeviceInformation(0x62F06927410F) { ModelNumber = "ZTKA-IR57" };
        Assert.Equal(RemoteModelType.GoogleZTKAIR57,
            RemoteCatalog.RefineModelTypeFromHardware(RemoteModelType.GoogleGY3LE, info));

        // A GY3LE label on the same VID/PID stays GY3LE.
        var gy3leInfo = new RemoteDeviceInformation(0x62F06927410F) { ModelNumber = "GY3LE" };
        Assert.Null(RemoteCatalog.RefineModelTypeFromHardware(RemoteModelType.GoogleGY3LE, gy3leInfo));
    }

    [Fact]
    public void CapsWith134ByteFrameUseInBandHeaderAt8kHz()
    {
        // ZTKA-IR57 caps: version 1.0, codecs=0x01 (8 kHz), frame size 134.
        byte[] capsBytes = [0x0B, 0x01, 0x00, 0x01, 0x03, 0x00, 0x86, 0x00, 0x00];
        var caps = ATVVProtocol.ParseCapabilities(capsBytes, allowingLegacyLayout: false);
        Assert.NotNull(caps);
        Assert.Equal((byte)0x01, caps.SelectedCodec);
        Assert.Equal(8000.0, caps.SampleRate);
        Assert.Equal(134, caps.FrameSize);
        Assert.Equal(ATVVFrameFormat.InBandSixByteHeader, caps.FrameFormat);

        // Standard 16 kHz / 120-byte frames keep raw ADPCM layout.
        byte[] rawCaps = [0x0B, 0x01, 0x00, 0x02, 0x03, 0x00, 0x78, 0x00, 0x00];
        var raw = ATVVProtocol.ParseCapabilities(rawCaps, allowingLegacyLayout: false);
        Assert.NotNull(raw);
        Assert.Equal(ATVVFrameFormat.RawAdpcm, raw.FrameFormat);
    }
}
