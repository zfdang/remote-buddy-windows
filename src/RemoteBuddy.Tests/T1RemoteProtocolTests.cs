// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;
using RemoteBuddy.Core.Remotes;
using RemoteBuddy.Platform.Windows.Input;
using RemoteBuddy.Platform.Windows.Bluetooth;
using Xunit;

namespace RemoteBuddy.Tests;

public class T1RemoteProtocolTests
{
    [Theory]
    [InlineData("t1-remote", true)]
    [InlineData("T1 Remote", true)]
    [InlineData("t1_remote", true)]
    [InlineData("t1", true)]
    [InlineData("T1", true)]
    [InlineData("Air Mouse T1", true)]
    [InlineData("BT100", false)]
    [InlineData("Headset1", false)]
    [InlineData("Xiaomi Remote", false)]
    [InlineData("Chromecast Remote", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsCandidate_MatchesExpectedNames(string? name, bool expected)
    {
        Assert.Equal(expected, T1RemoteProtocol.IsCandidate(name));
    }

    [Theory]
    [InlineData(0x01)] // Left Ctrl
    [InlineData(0x02)] // Left Shift
    [InlineData(0x03)] // Ctrl + Shift
    [InlineData(0x04)] // Left Alt
    public void Report1_EightByteWithoutReportId_DoesNotStripModifierByte(byte modifier)
    {
        byte[] report8WithMenu = [modifier, 0, 0x65, 0, 0, 0, 0, 0];
        Assert.True(T1RemoteProtocol.TryParseReport(report8WithMenu, out var buttons, out bool voiceHold));
        Assert.Single(buttons);
        Assert.Equal(RemoteButton.Menu, buttons[0]);
        Assert.False(voiceHold);
    }

    [Fact]
    public void Report1_DecodesMenuAndVoiceHold()
    {
        // Report 1 with Menu key (0x65)
        byte[] menuReport = [1, 0, 0, 0x65, 0, 0, 0, 0, 0];
        Assert.True(T1RemoteProtocol.TryParseReport(menuReport, out var buttons, out bool voiceHold));
        Assert.Single(buttons);
        Assert.Equal(RemoteButton.Menu, buttons[0]);
        Assert.False(voiceHold);

        // Report 1 with Voice Hold (0xAA)
        byte[] voiceReport = [1, 0, 0, 0xAA, 0, 0, 0, 0, 0];
        Assert.True(T1RemoteProtocol.TryParseReport(voiceReport, out buttons, out voiceHold));
        Assert.Empty(buttons);
        Assert.True(voiceHold);
    }

    [Fact]
    public void Report1_PassesThroughOkAndArrowKeys_WithoutCustomMapping()
    {
        // Report 1 with OK / Enter (0x28)
        byte[] okReport = [1, 0, 0, 0x28, 0, 0, 0, 0, 0];
        var result = T1RemoteProtocol.DecodeReport(okReport);
        Assert.Equal(T1RemoteProtocol.DecodeStatus.Usages, result.Status);
        Assert.Empty(result.Buttons); // Not intercepted as custom mapped button
        Assert.Contains(RemoteButton.Ok, result.PassthroughButtons); // Observed passthrough
    }

    [Fact]
    public void Report2_DecodesConsumerControlButtons()
    {
        // Back (0x0224)
        byte[] backReport = [2, 0x24, 0x02];
        Assert.True(T1RemoteProtocol.TryParseReport(backReport, out var buttons, out _));
        Assert.Equal([RemoteButton.Back], buttons);

        // Home (0x0223)
        byte[] homeReport = [2, 0x23, 0x02];
        Assert.True(T1RemoteProtocol.TryParseReport(homeReport, out buttons, out _));
        Assert.Equal([RemoteButton.Home], buttons);

        // Mute (0x00E2)
        byte[] muteReport = [2, 0xE2, 0x00];
        Assert.True(T1RemoteProtocol.TryParseReport(muteReport, out buttons, out _));
        Assert.Equal([RemoteButton.Mute], buttons);

        // VolumeUp (0x00E9)
        byte[] volUpReport = [2, 0xE9, 0x00];
        Assert.True(T1RemoteProtocol.TryParseReport(volUpReport, out buttons, out _));
        Assert.Equal([RemoteButton.VolumeUp], buttons);

        // VolumeDown (0x00EA)
        byte[] volDownReport = [2, 0xEA, 0x00];
        Assert.True(T1RemoteProtocol.TryParseReport(volDownReport, out buttons, out _));
        Assert.Equal([RemoteButton.VolumeDown], buttons);

        // Release (0x0000)
        byte[] releaseReport = [2, 0x00, 0x00];
        Assert.True(T1RemoteProtocol.TryParseReport(releaseReport, out buttons, out _));
        Assert.Empty(buttons);
    }

    [Fact]
    public void HidDiagnostics_PreserveRemoteReportsWithoutLoggingRearKeyboardPayload()
    {
        byte[] consumer = [2, 0x21, 0x02];
        byte[] keyboard = [1, 0, 0, 0x04, 0x05, 0x06, 0, 0, 0];
        Assert.Equal(" report=022102", HidDeviceReader.FormatDiagnosticReport(consumer, RemoteModelType.T1Remote));
        Assert.Empty(HidDeviceReader.FormatDiagnosticReport(keyboard, RemoteModelType.T1Remote));
        Assert.Empty(HidDeviceReader.FormatDiagnosticReport(keyboard.AsSpan(1), RemoteModelType.T1Remote));
        Assert.Empty(HidDeviceReader.FormatDiagnosticReport(keyboard, RemoteModelType.XiaomiRC003, keyboardCollection: true));
        Assert.Empty(HidDeviceReader.FormatDiagnosticReport(consumer, RemoteModelType.T1Remote, keyboardCollection: true));
        Assert.Empty(HidDeviceReader.FormatDiagnosticReport(consumer, RemoteModelType.T1Remote, keyboardCollection: null));
        Assert.Empty(HidDeviceReader.FormatDiagnosticReport([0x7F, 0, 1, 2, 3, 4, 5, 6, 7], RemoteModelType.T1Remote));
        Assert.Equal(" report=040001020304050607",
            HidDeviceReader.FormatDiagnosticReport([0x04, 0, 1, 2, 3, 4, 5, 6, 7], RemoteModelType.T1Remote));
        Assert.Equal(" report=5A0001020304050607",
            HidDeviceReader.FormatDiagnosticReport([0x5A, 0, 1, 2, 3, 4, 5, 6, 7], RemoteModelType.T1Remote));
    }

    [Fact]
    public void AtvvDiagnostics_PreserveStopControlAndExcludeAudioPredictor()
    {
        string stop = WinRtBluetoothManager.FormatControlDiagnostic([0x00, 0x01]);
        Assert.Contains("bytes=0001", stop);
        string sync = WinRtBluetoothManager.FormatControlDiagnostic([0x0A, 0, 0, 42, 0xDE, 0xAD, 6]);
        Assert.Contains("frame=42", sync);
        Assert.Contains("stepIndex=6", sync);
        Assert.DoesNotContain("DEAD", sync);
        Assert.Equal("ATVV control in: opcode=0x0A, len=6, malformed=true",
            WinRtBluetoothManager.FormatControlDiagnostic([0x0A, 0, 0, 42, 0xDE, 0xAD]));
    }

    [Fact]
    public void DirectHid_SearchAndVoiceHold_SignalOnlyNativeGuard()
    {
        using var reader = new HidDeviceReader();
        int evidence = 0;
        reader.PhysicalVoiceKeyPressed += () => evidence++;
        var definition = RemoteCatalog.Get(RemoteModelType.T1Remote);
        var search = reader.DecodeButtonReport(definition, [0x02, 0x21, 0x02]);
        Assert.Empty(search.Buttons);
        Assert.False(search.VoiceHoldPressed);
        Assert.Equal(1, evidence);
        reader.DecodeButtonReport(definition, [0x02, 0, 0]);
        reader.DecodeButtonReport(definition, [1, 0, 0, 0x04, 0, 0, 0, 0, 0]);
        Assert.Equal(1, evidence);
        Assert.True(reader.DecodeButtonReport(definition, [1, 0, 0, 0xAA, 0, 0, 0, 0, 0]).VoiceHoldPressed);
        Assert.Equal(2, evidence);
    }

    [Fact]
    public void ConsumerSearchFromIssue80_DoesNotProduceAnAppButtonOrVoiceEvent()
    {
        var report = T1RemoteProtocol.DecodeReport([0x02, 0x21, 0x02]);

        Assert.Equal(T1RemoteProtocol.DecodeStatus.Ignore, report.Status);
        Assert.Empty(report.Buttons);
        Assert.False(report.VoiceHoldPressed);
    }

    [Fact]
    public void Report3_DecodesPowerButton()
    {
        // System power (0x01)
        byte[] powerReport = [3, 0x01];
        Assert.True(T1RemoteProtocol.TryParseReport(powerReport, out var buttons, out _));
        Assert.Equal([RemoteButton.Power], buttons);

        // Power release (0x00)
        byte[] powerRelease = [3, 0x00];
        Assert.True(T1RemoteProtocol.TryParseReport(powerRelease, out buttons, out _));
        Assert.Empty(buttons);
    }

    [Fact]
    public void Report4AndVendorReport_AreIgnored_WithoutError()
    {
        byte[] mouseReport = [4, 0x00, 0x10, 0x20];
        var mouseResult = T1RemoteProtocol.DecodeReport(mouseReport);
        Assert.Equal(T1RemoteProtocol.DecodeStatus.Ignore, mouseResult.Status);

        byte[] vendorReport = [0x5A, 0x01, 0x02, 0x03];
        var vendorResult = T1RemoteProtocol.DecodeReport(vendorReport);
        Assert.Equal(T1RemoteProtocol.DecodeStatus.Ignore, vendorResult.Status);
    }

    [Fact]
    public void Definition_SupportsSecondPressVoiceStopAndHogpVoiceSearchReport()
    {
        var definition = RemoteCatalog.Get(RemoteModelType.T1Remote);
        Assert.True(definition.Capabilities.StopsOnSecondPressAudioStart);
        Assert.True(definition.Capabilities.SupportsHidVoiceSearchFallback);
        Assert.True(definition.IsSpecialVoiceSearchHidReport([0x02, 0x21, 0x02]));
        Assert.True(definition.IsSpecialVoiceSearchHidReport([0x21, 0x02]));
        Assert.False(definition.IsSpecialVoiceSearchHidReport([0x00, 0x00]));
        Assert.False(definition.IsSpecialVoiceSearchHidReport([0x02, 0x24, 0x02]));
    }

    [Fact]
    public async Task SecondPressStartSearch_WhileStreamingOnT1_StopsVoiceSession()
    {
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = "T1-Remote",
            StartAudioHandlerForTest = () => true
        };
        manager.SetReadyForTest();
        manager.SetSessionStateForTest(BluetoothSessionState.Streaming, sessionId: 7);

        var closeTcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendClosePacketHandlerForTest = sessionId =>
        {
            closeTcs.TrySetResult(sessionId);
            return Task.CompletedTask;
        };

        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeStartSearch]);

        Assert.Equal((byte)7, await closeTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Theory]
    [InlineData("T1-Remote")]
    [InlineData("G10_REMOTE")]
    public async Task SecondPressStartSearch_LateHidAfterStop_DoesNotReopenMicrophone(string name)
    {
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = name,
            StartAudioHandlerForTest = () => true,
            TickCountProviderForTest = () => 1000L,
            HidVoiceSearchFallbackDelayMsForTest = 5000
        };
        manager.SetReadyForTest();
        manager.SetSessionStateForTest(BluetoothSessionState.Streaming, sessionId: 7);
        manager.SendClosePacketHandlerForTest = _ =>
        {
            manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStop, 0]);
            return Task.CompletedTask;
        };

        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeStartSearch]);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (manager.SessionStateForTest != BluetoothSessionState.Idle)
            await Task.Delay(10, timeout.Token);

        manager.TickCountProviderForTest = () => 1063L;
        manager.NotifyHidVoiceSearchFallback(0, true, HidVoiceSearchSource.WudfTap);
        Assert.False(manager.HasPendingHidVoiceSearchFallbackForTest);
        manager.NotifyHidVoiceSearchFallback(0, false, HidVoiceSearchSource.WudfTap);

        // Only one press is paired. A subsequent HID-only press must still work.
        manager.NotifyHidVoiceSearchFallback(0, true, HidVoiceSearchSource.WudfTap);
        Assert.True(manager.HasPendingHidVoiceSearchFallbackForTest);
    }

    [Fact]
    public async Task SecondPressAudioStart_WhileStreamingOnT1_StopsVoiceSession()
    {
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = "T1-Remote",
            StartAudioHandlerForTest = () => true
        };
        manager.SetReadyForTest();
        manager.SetSessionStateForTest(BluetoothSessionState.Streaming, sessionId: 7);

        var closedSessions = new List<byte>();
        var closeTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendClosePacketHandlerForTest = sessionId =>
        {
            lock (closedSessions)
            {
                closedSessions.Add(sessionId);
                if (closedSessions.Count >= 2)
                    closeTcs.TrySetResult(true);
            }
            return Task.CompletedTask;
        };

        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x00, 0x02, 8]);

        await closeTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Contains((byte)8, closedSessions);
        Assert.Contains((byte)7, closedSessions);
    }

    [Fact]
    public async Task HidVoiceSearchFallback_WhileStreamingOnT1WithoutAtvv_StopsVoiceSession()
    {
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = "T1-Remote",
            StartAudioHandlerForTest = () => true,
            HidVoiceSearchFallbackDelayMsForTest = 20
        };
        manager.SetReadyForTest();
        manager.SetSessionStateForTest(BluetoothSessionState.Streaming, sessionId: 5);

        var closeTcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendClosePacketHandlerForTest = sessionId =>
        {
            closeTcs.TrySetResult(sessionId);
            return Task.CompletedTask;
        };

        manager.NotifyHidVoiceSearchFallback(0, isDown: true, HidVoiceSearchSource.WudfTap);

        Assert.Equal((byte)5, await closeTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }
}
