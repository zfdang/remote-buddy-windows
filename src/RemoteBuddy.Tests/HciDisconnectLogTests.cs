// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Platform.Windows.Input;
using Xunit;

namespace RemoteBuddy.Tests;

[Collection("AppLogger")]
public class HciDisconnectLogTests : IDisposable
{
    private readonly string _tempLogDir;

    public HciDisconnectLogTests()
    {
        _tempLogDir = Path.Combine(Path.GetTempPath(), "VIB_HciLog_" + Guid.NewGuid().ToString("N"));
        AppLogger.ResetForTesting();
        AppLogger.Initialize(_tempLogDir);
    }

    public void Dispose()
    {
        AppLogger.ResetForTesting();
        try
        {
            if (Directory.Exists(_tempLogDir))
            {
                Directory.Delete(_tempLogDir, recursive: true);
            }
        }
        catch
        {
            // Ignore test cleanup errors
        }
    }

    private static byte[] CreateAclPacket(byte opcode, ushort attrHandle, byte[] payload, ushort connectionHandle)
    {
        ushort l2capLen = (ushort)(3 + payload.Length);
        ushort aclDataLen = (ushort)(4 + l2capLen);

        byte[] packet = new byte[4 + 4 + 3 + payload.Length];
        packet[0] = (byte)(connectionHandle & 0xFF);
        packet[1] = (byte)(0x20 | ((connectionHandle >> 8) & 0x0F));
        packet[2] = (byte)(aclDataLen & 0xFF);
        packet[3] = (byte)((aclDataLen >> 8) & 0xFF);
        packet[4] = (byte)(l2capLen & 0xFF);
        packet[5] = (byte)((l2capLen >> 8) & 0xFF);
        packet[6] = 0x04; // CID 4 = ATT
        packet[7] = 0x00;
        packet[8] = opcode;
        packet[9] = (byte)(attrHandle & 0xFF);
        packet[10] = (byte)((attrHandle >> 8) & 0xFF);
        payload.CopyTo(packet, 11);
        return packet;
    }

    [Theory]
    [InlineData(0x13, "RemoteUserTerminated")]
    [InlineData(0x16, "LocalHostTerminated")]
    [InlineData(0x08, "ConnectionTimeout")]
    [InlineData(0x22, "LmpTimeout")]
    [InlineData(0x3E, "ConnectionFailedToBeEstablished")]
    [InlineData(0x2F, "Other")]
    public void ProcessPacket_UnmatchedHciDisconnectionComplete_LogsReason(byte reason, string reasonText)
    {
        using var receiver = new ChromecastEtwReceiver();
        receiver.SetSources([new EtwButtonSource(0x47545178720B, Guid.NewGuid(), EtwProtocolKind.GoogleG9N9N)]);

        receiver.ProcessPacket(2, [0x05, 0x04, 0x00, 0x40, 0x00, reason]);

        string log = File.ReadAllText(AppLogger.CurrentLogFilePath);
        Assert.Contains($"ETW HCI disconnection complete: acl=0x0040, hciStatus=0x00, hciReason=0x{reason:X2} ({reasonText}), matched=none", log);
    }

    [Fact]
    public void ProcessPacket_NonZeroStatusHciDisconnectionComplete_LogsStatusAndSkipsCleanup()
    {
        using var receiver = new ChromecastEtwReceiver();
        const ulong addr = 0x112233445566;
        receiver.SetSources([new EtwButtonSource(addr, new Guid("00112233-4455-6677-8899-aabbccddeeff"), EtwProtocolKind.GoogleG9N9N)]);
        var disconnected = new List<ulong>();
        receiver.DeviceDisconnected += disconnected.Add;

        byte[] request = CreateAclPacket(0x06, 0x0001,
            [0xFF, 0xFF, 0x00, 0x28, 0xFF, 0xEE, 0xDD, 0xCC, 0xBB, 0xAA, 0x99, 0x88, 0x77, 0x66, 0x55, 0x44, 0x33, 0x22, 0x11, 0x00],
            0x0040);
        byte[] response = CreateAclPacket(0x01, 0x0106, [0x00, 0x0A], 0x0040);
        receiver.ProcessPacket(4, request);
        receiver.ProcessPacket(3, response);

        receiver.ProcessPacket(2, [0x05, 0x04, 0x02, 0x40, 0x20, 0x13, 0x00, 0x00]);

        Assert.Empty(disconnected);
        string log = File.ReadAllText(AppLogger.CurrentLogFilePath);
        Assert.Contains("ETW HCI disconnection complete: acl=0x0040, hciStatus=0x02, hciReason=0x13 (RemoteUserTerminated), cleanup=skipped", log);
    }

    [Fact]
    public void ProcessPacket_BoundHciDisconnectionComplete_LogsReasonAndAddress()
    {
        using var receiver = new ChromecastEtwReceiver();
        const ulong addr = 0x112233445566;
        receiver.SetSources([new EtwButtonSource(addr, new Guid("00112233-4455-6677-8899-aabbccddeeff"), EtwProtocolKind.GoogleG9N9N)]);
        var disconnected = new List<ulong>();
        receiver.DeviceDisconnected += disconnected.Add;

        byte[] request = CreateAclPacket(0x06, 0x0001,
            [0xFF, 0xFF, 0x00, 0x28, 0xFF, 0xEE, 0xDD, 0xCC, 0xBB, 0xAA, 0x99, 0x88, 0x77, 0x66, 0x55, 0x44, 0x33, 0x22, 0x11, 0x00],
            0x0040);
        byte[] response = CreateAclPacket(0x01, 0x0106, [0x00, 0x0A], 0x0040);
        receiver.ProcessPacket(4, request);
        receiver.ProcessPacket(3, response);

        receiver.ProcessPacket(2, [0x05, 0x04, 0x00, 0x40, 0x20, 0x13, 0x00, 0x00]);

        Assert.Equal([addr], disconnected);
        string log = File.ReadAllText(AppLogger.CurrentLogFilePath);
        Assert.Contains($"ETW HCI disconnection complete: addr=0x{addr:X12}, acl=0x0040, hciStatus=0x00, hciReason=0x13 (RemoteUserTerminated)", log);
    }
}
