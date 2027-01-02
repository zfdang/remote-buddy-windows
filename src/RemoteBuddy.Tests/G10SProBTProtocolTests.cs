// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Audio;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;
using RemoteBuddy.Core.Remotes;
using RemoteBuddy.Platform.Windows.Bluetooth;
using RemoteBuddy.Platform.Windows.Input;
using Xunit;

namespace RemoteBuddy.Tests;

[Collection("AppLogger")]
public class G10SProBTProtocolTests
{
    [Theory]
    [InlineData("G10_REMOTE", true)]
    [InlineData("g10_remote", true)]
    [InlineData("G10-REMOTE", true)]
    [InlineData("G10S Pro BT", true)]
    [InlineData("G10S Pro", true)]
    [InlineData("G10S", true)]
    [InlineData("G10", true)]
    [InlineData("  g10  ", true)]
    [InlineData("My G10 Voice Remote", true)]
    [InlineData("Google TV G10", false)]
    [InlineData("Google G10", false)]
    [InlineData("Google TV G10 Remote", false)]
    [InlineData("B21", false)]
    [InlineData("T1-Remote", false)]
    [InlineData("T1", false)]
    [InlineData("Chromecast Remote", false)]
    [InlineData("Xiaomi Remote", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsCandidate_MatchesExpectedNames(string? name, bool expected)
    {
        Assert.Equal(expected, G10SProBTProtocol.IsCandidate(name));
    }

    [Theory]
    [InlineData(0x52, RemoteButton.Up)]
    [InlineData(0x51, RemoteButton.Down)]
    [InlineData(0x50, RemoteButton.Left)]
    [InlineData(0x4F, RemoteButton.Right)]
    [InlineData(0x28, RemoteButton.Ok)]
    [InlineData(0x65, RemoteButton.Menu)]
    [InlineData(0x4B, RemoteButton.PageUp)]
    [InlineData(0x4E, RemoteButton.PageDown)]
    [InlineData(0x2A, RemoteButton.Delete)]
    public void Report1_NineByteWithReportId_DecodesKeyboardButtons(byte usage, RemoteButton expected)
    {
        byte[] report = [0x01, 0x00, 0x00, usage, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.True(G10SProBTProtocol.TryParseReport(report, out var buttons, out bool voiceHold));
        Assert.Single(buttons);
        Assert.Equal(expected, buttons[0]);
        Assert.False(voiceHold);
    }

    [Fact]
    public void Report1_EightByteWithoutReportId_DecodesKeyboardButtonsAndRelease()
    {
        byte[] press = [0x00, 0x00, 0x4B, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.True(G10SProBTProtocol.TryParseReport(press, out var buttons, out bool voiceHold));
        Assert.Single(buttons);
        Assert.Equal(RemoteButton.PageUp, buttons[0]);
        Assert.False(voiceHold);

        byte[] release = [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
        Assert.True(G10SProBTProtocol.TryParseReport(release, out var releasedButtons, out voiceHold));
        Assert.Empty(releasedButtons);
        Assert.False(voiceHold);
    }

    [Theory]
    [InlineData(0x0223, RemoteButton.Home)]
    [InlineData(0x0224, RemoteButton.Back)]
    [InlineData(0x00E9, RemoteButton.VolumeUp)]
    [InlineData(0x00EA, RemoteButton.VolumeDown)]
    [InlineData(0x00E2, RemoteButton.Mute)]
    [InlineData(0x00CD, RemoteButton.PlayPause)]
    public void Report2_ConsumerControl_DecodesButtons(ushort usage, RemoteButton expected)
    {
        byte[] report3 = [0x02, (byte)(usage & 0xFF), (byte)(usage >> 8)];
        Assert.True(G10SProBTProtocol.TryParseReport(report3, out var buttons, out bool voiceHold));
        Assert.Single(buttons);
        Assert.Equal(expected, buttons[0]);
        Assert.False(voiceHold);

        byte[] report2 = [(byte)(usage & 0xFF), (byte)(usage >> 8)];
        Assert.True(G10SProBTProtocol.TryParseReport(report2, out var buttons2, out voiceHold));
        Assert.Single(buttons2);
        Assert.Equal(expected, buttons2[0]);
        Assert.False(voiceHold);
    }

    [Fact]
    public void Report2_VoiceSearch0221_IsIgnoredByParserAndDetectedAsSpecialVoiceSearch()
    {
        byte[] report = [0x02, 0x21, 0x02];
        Assert.False(G10SProBTProtocol.TryParseReport(report, out var buttons, out bool voiceHold));
        Assert.Empty(buttons);
        Assert.False(voiceHold);

        var def = RemoteCatalog.Get(RemoteModelType.G10SProBT);
        Assert.True(def.IsSpecialVoiceSearchHidReport(report));

        // Raw 2-byte Consumer Control report (no Report ID) must also be detected and ignored.
        byte[] rawReport2 = [0x21, 0x02];
        Assert.True(def.IsSpecialVoiceSearchHidReport(rawReport2));
        Assert.False(G10SProBTProtocol.TryParseReport(rawReport2, out var rawButtons, out bool rawVoiceHold));
        Assert.Empty(rawButtons);
        Assert.False(rawVoiceHold);
        var resolvedRaw2 = RawInputReceiver.ResolveHidReport(def, [0x0221], rawReport2);
        Assert.False(resolvedRaw2.Recognized);
        Assert.Empty(resolvedRaw2.Buttons);
        Assert.False(resolvedRaw2.VoiceHoldPressed);

        // RawInputReceiver must keep recognized=false when HidP_GetUsages reports 0x0221
        // so held Consumer Control buttons are not erroneously released.
        var resolved = RawInputReceiver.ResolveHidReport(def, [0x0221], report);
        Assert.False(resolved.Recognized);
        Assert.Empty(resolved.Buttons);
        Assert.False(resolved.VoiceHoldPressed);

        // Normal Consumer release frame (no active usages) still resolves as recognized empty.
        var released = RawInputReceiver.ResolveHidReport(def, ReadOnlySpan<ushort>.Empty, [0x02, 0x00, 0x00]);
        Assert.True(released.Recognized);
        Assert.Empty(released.Buttons);

        // Unmapped non-voice usages on other remotes keep prior recognized=true behavior.
        var t1Def = RemoteCatalog.Get(RemoteModelType.T1Remote);
        var t1Unmapped = RawInputReceiver.ResolveHidReport(t1Def, [0x00B0], [0x02, 0xB0, 0x00]);
        Assert.True(t1Unmapped.Recognized);
        Assert.Empty(t1Unmapped.Buttons);
    }

    [Fact]
    public void Report3_SystemControl_DecodesPowerAndRelease()
    {
        byte[] powerWithId = [0x03, 0x01];
        Assert.True(G10SProBTProtocol.TryParseReport(powerWithId, out var buttons, out _));
        Assert.Single(buttons);
        Assert.Equal(RemoteButton.Power, buttons[0]);

        byte[] releaseWithId = [0x03, 0x00];
        Assert.True(G10SProBTProtocol.TryParseReport(releaseWithId, out var released, out _));
        Assert.Empty(released);

        byte[] powerSingleByte = [0x81];
        Assert.True(G10SProBTProtocol.TryParseReport(powerSingleByte, out var buttons1, out _));
        Assert.Single(buttons1);
        Assert.Equal(RemoteButton.Power, buttons1[0]);
    }

    [Fact]
    public void Report4AndVendor0x5A_AreIgnored()
    {
        byte[] mouseReport = [0x04, 0x01, 0x05, 0xFC, 0x00];
        Assert.False(G10SProBTProtocol.TryParseReport(mouseReport, out var mouseButtons, out _));
        Assert.Empty(mouseButtons);

        byte[] vendorReport = [0x5A, 0x01, 0x02, 0x03];
        Assert.False(G10SProBTProtocol.TryParseReport(vendorReport, out var vendorButtons, out _));
        Assert.Empty(vendorButtons);
    }

    [Fact]
    public void SharedVidPid_0x620A_0x0407_DoesNotCollideBetweenG10SAndT1()
    {
        Assert.Equal(RemoteModelType.G10SProBT, RemoteCatalog.DetectModelTypeByName("G10_REMOTE"));
        Assert.Equal(RemoteModelType.T1Remote, RemoteCatalog.DetectModelTypeByName("T1-Remote"));

        var g10sDef = RemoteCatalog.Get(RemoteModelType.G10SProBT);
        var t1Def = RemoteCatalog.Get(RemoteModelType.T1Remote);
        Assert.False(g10sDef.MatchesPnpId(0x620A, 0x0407));
        Assert.True(t1Def.MatchesPnpId(0x620A, 0x0407));

        // Bare VID/PID without BLE name falls back to T1Remote.
        Assert.Equal(RemoteModelType.T1Remote, RemoteCatalog.InferModelTypeFromHid(0x620A, 0x0407, null));
        // Keyword-based HID path resolves to G10SProBT both with zero and real shared VID/PID.
        Assert.Equal(RemoteModelType.G10SProBT, RemoteCatalog.InferModelTypeFromHid(0, 0, @"\\?\HID#G10_REMOTE#0001"));
        Assert.Equal(
            RemoteModelType.G10SProBT,
            RemoteCatalog.InferModelTypeFromHid(0x620A, 0x0407, @"\\?\HID#G10_REMOTE&VID_620A&PID_0407#0001"));

        // Hardware PnP refinement must never overwrite an already-identified G10SProBT with T1Remote.
        var pnpInfo = new RemoteDeviceInformation(0x112233445566, PnpId: (0x620A, 0x0407), ProductVersion: 0x0001);
        Assert.Equal(
            RemoteModelType.G10SProBT,
            RemoteDevice.RefineModelTypeFromHardware(RemoteModelType.G10SProBT, pnpInfo));
    }

    [Fact]
    public void Definition_MetadataCapabilitiesNativeKeysAndMappings_AreConsistent()
    {
        var def = RemoteCatalog.Get(RemoteModelType.G10SProBT);
        Assert.True(def.Capabilities.RequiresAudioDcBlocker);
        Assert.True(def.Capabilities.StopsOnSecondPressAudioStart);
        Assert.True(def.Capabilities.SupportsHidVoiceSearchFallback);
        Assert.False(def.Capabilities.SupportsSmartToggleVoiceMode);
        Assert.False(RemoteCatalog.Get(RemoteModelType.GoogleG9N9N).Capabilities.SupportsHidVoiceSearchFallback);

        Assert.True(def.NativeKeys.TryGetValue(RemoteButton.PlayPause, out var playPausePolicy));
        Assert.Equal(NativeKeyBehavior.MediaPlayPause, playPausePolicy.Behavior);
        Assert.True(def.NativeKeys.TryGetValue(RemoteButton.Menu, out var menuPolicy));
        Assert.Equal(NativeKeyBehavior.Apps, menuPolicy.Behavior);
        Assert.True(def.NativeKeys.TryGetValue(RemoteButton.Voice, out var voicePolicy));
        Assert.Equal(NativeKeyBehavior.BrowserSearch, voicePolicy.Behavior);

        // The 8 HID Keyboard buttons are intercepted by the hook and replayed through
        // explicit in-app default mappings that match their native HID keys.
        Dictionary<RemoteButton, ButtonAction> keyboardDefaults = new()
        {
            [RemoteButton.Up] = ButtonAction.ArrowUp,
            [RemoteButton.Down] = ButtonAction.ArrowDown,
            [RemoteButton.Left] = ButtonAction.ArrowLeft,
            [RemoteButton.Right] = ButtonAction.ArrowRight,
            [RemoteButton.Ok] = ButtonAction.ReturnKey,
            [RemoteButton.PageUp] = ButtonAction.PageUp,
            [RemoteButton.PageDown] = ButtonAction.PageDown,
            [RemoteButton.Delete] = ButtonAction.DeleteBackward
        };

        var mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.G10SProBT);
        Assert.Equal(16, mappings.Count);
        foreach (var (btn, expected) in keyboardDefaults)
        {
            var mapping = Assert.Single(mappings, m => m.Button == btn);
            Assert.Equal(expected, mapping.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        }

        var pageUpMapping = Assert.Single(mappings, m => m.Button == RemoteButton.PageUp);
        Assert.Equal(ButtonAction.RepeatSingleClick, pageUpMapping.GetEffectiveAction(ButtonTrigger.LongPress).Action);
        var pageDownMapping = Assert.Single(mappings, m => m.Button == RemoteButton.PageDown);
        Assert.Equal(ButtonAction.RepeatSingleClick, pageDownMapping.GetEffectiveAction(ButtonTrigger.LongPress).Action);

        var deleteMapping = Assert.Single(mappings, m => m.Button == RemoteButton.Delete);
        Assert.Equal(ButtonAction.RepeatSingleClick, deleteMapping.GetEffectiveAction(ButtonTrigger.LongPress).Action);

        // OK sends Enter on tap and Send (Ctrl+Enter) on hold.
        var okMapping = Assert.Single(mappings, m => m.Button == RemoteButton.Ok);
        Assert.Equal(ButtonAction.ReturnKey, okMapping.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.CommandReturn, okMapping.GetConfiguredAction(ButtonTrigger.LongPress).Action);

        // Menu defaults to OpenCommonPhrases on single click with long press disabled (hardware toggles backlight).
        var menuMapping = Assert.Single(mappings, m => m.Button == RemoteButton.Menu);
        Assert.Equal(ButtonAction.OpenCommonPhrases, menuMapping.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.Disabled, menuMapping.GetConfiguredAction(ButtonTrigger.LongPress).Action);

        // Power (COL03 System Control) is zeroed by the WUDFHost hook, so the app
        // owns it and leaves it Disabled by default; it stays fully configurable.
        // Air mouse (Report 4) is non-managed by the WUDFHost hook and ignored by the protocol so Windows keeps native mouse behavior.
        var powerMapping = Assert.Single(mappings, m => m.Button == RemoteButton.Power);
        Assert.Equal(ButtonAction.Disabled, powerMapping.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.Disabled, powerMapping.GetConfiguredAction(ButtonTrigger.LongPress).Action);
        Assert.False(RemoteDevice.IsSingleClickOnlyButton(RemoteModelType.G10SProBT, RemoteButton.Power));
        Assert.Equal(ButtonActionCategory.SystemAndMedia, ButtonActionCatalog.GetCategory(ButtonAction.SystemPower));

        // Back shares a physical key with Home (long press emits Home in firmware), so Back has no default long press.
        var backMapping = Assert.Single(mappings, m => m.Button == RemoteButton.Back);
        Assert.Equal(ButtonAction.Escape, backMapping.GetConfiguredAction(ButtonTrigger.SingleClick).Action);
        Assert.Equal(ButtonAction.Disabled, backMapping.GetConfiguredAction(ButtonTrigger.LongPress).Action);

        // Back/Home share one physical key and Menu long press toggles backlight in hardware,
        // so app-level DoubleClick/LongPress gestures must be unavailable on all three.
        foreach (var btn in new[] { RemoteButton.Back, RemoteButton.Home, RemoteButton.Menu })
        {
            Assert.True(RemoteDevice.IsSingleClickOnlyButton(RemoteModelType.G10SProBT, btn));
            Assert.False(RemoteDevice.IsSingleClickOnlyButton(RemoteModelType.T1Remote, btn));
            Assert.False(RemoteDevice.IsSingleClickOnlyButton(RemoteModelType.GoogleG9N9N, btn));
        }
        Assert.False(RemoteDevice.IsSingleClickOnlyButton(RemoteModelType.G10SProBT, RemoteButton.PlayPause));
        Assert.False(RemoteDevice.IsSingleClickOnlyButton(RemoteModelType.G10SProBT, RemoteButton.VolumeUp));

        var device = new RemoteDevice { ModelType = RemoteModelType.G10SProBT };
        Assert.True(device.IsG10SProBT);
        Assert.False(device.IsT1);
        Assert.False(device.IsXiaomi);
        Assert.False(device.IsG9N9N);
    }

    [Fact]
    public void PcmPostprocessor_DcBlocker_RemovesConstantOffsetWhenEnabled()
    {
        var postprocessor = new PcmPostprocessor();

        short[] withoutDcRemoval = new short[400];
        Array.Fill(withoutDcRemoval, (short)2000);
        postprocessor.Process(withoutDcRemoval, gain: 1.0f, removeDC: false);
        Assert.All(withoutDcRemoval, sample => Assert.Equal((short)2000, sample));

        short[] withDcRemoval = new short[400];
        Array.Fill(withDcRemoval, (short)2000);
        postprocessor.Process(withDcRemoval, gain: 1.0f, removeDC: true);
        // After 400 samples at pole 0.99, 2000 * 0.99^399 ≈ 36; tail should be near zero.
        Assert.InRange(Math.Abs(withDcRemoval[^1]), 0, 60);

        postprocessor.Reset();
        short[] afterReset = [2000];
        postprocessor.Process(afterReset, gain: 1.0f, removeDC: true);
        // First sample after reset starts from zero state: y[0] = x[0] - 0 + 0 = 2000.
        Assert.Equal((short)2000, afterReset[0]);
    }

    [Fact]
    public void RawInputReceiver_MapsPageUpPageDownDeleteAndPlayPause()
    {
        Assert.Equal(RemoteButton.PageUp, RawInputReceiver.MapVirtualKeyToRemoteButton(0x21));
        Assert.Equal(RemoteButton.PageDown, RawInputReceiver.MapVirtualKeyToRemoteButton(0x22));
        Assert.Equal(RemoteButton.Delete, RawInputReceiver.MapVirtualKeyToRemoteButton(0x08));
        Assert.Equal(RemoteButton.PlayPause, RawInputReceiver.MapVirtualKeyToRemoteButton(0xB3));
    }

    [Fact]
    public async Task SecondPressAudioStart_WhileStreamingOnG10S_StopsVoiceSession()
    {
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = "G10_REMOTE"
        };

        var closedSessions = new List<byte>();
        var closeSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendClosePacketHandlerForTest = sessionId =>
        {
            lock (closedSessions)
            {
                closedSessions.Add(sessionId);
                if (closedSessions.Contains(7) && closedSessions.Contains(8))
                {
                    closeSignal.TrySetResult(true);
                }
            }
            return Task.CompletedTask;
        };

        manager.SetSessionStateForTest(BluetoothSessionState.Streaming, sessionId: 7);

        // Simulate second press AUDIO_START (opcode=0x04, reason=0x00, codec=0x02, sessionId=8).
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x00, 0x02, 8]);

        await closeSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        lock (closedSessions)
        {
            Assert.Contains((byte)8, closedSessions);
            Assert.Contains((byte)7, closedSessions);
        }
    }

    [Fact]
    public async Task HidVoiceSearchFallback_IdleWithoutAtvv_SendsHostMicOpen()
    {
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = "G10_REMOTE",
            StartAudioHandlerForTest = () => true,
            HidVoiceSearchFallbackDelayMsForTest = 20
        };
        manager.SetReadyForTest();

        var openTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendMicrophoneOpenPacketHandlerForTest = packet =>
        {
            openTcs.TrySetResult(packet);
            return Task.FromResult(GattCommunicationStatus.Success);
        };

        manager.NotifyHidVoiceSearchFallback(0);

        byte[] sent = await openTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(new byte[] { 0x0C, 0x00 }, sent);
    }

    [Fact]
    public async Task HidVoiceSearchFallback_CanceledWhenAtvvStartSearchArrivesFirst()
    {
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = "G10_REMOTE",
            StartAudioHandlerForTest = () => true,
            HidVoiceSearchFallbackDelayMsForTest = 40
        };
        manager.SetReadyForTest();

        int openCount = 0;
        var firstOpenTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendMicrophoneOpenPacketHandlerForTest = packet =>
        {
            Interlocked.Increment(ref openCount);
            firstOpenTcs.TrySetResult(packet);
            return Task.FromResult(GattCommunicationStatus.Success);
        };

        manager.NotifyHidVoiceSearchFallback(0);
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeStartSearch]);
        await firstOpenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await Task.Delay(80);
        Assert.Equal(1, Volatile.Read(ref openCount));
    }

    [Fact]
    public async Task HidVoiceSearchFallback_PairsWithRecentAudioStartAndSkipsDuplicateAction()
    {
        long now = 1000;
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = "G10_REMOTE",
            StartAudioHandlerForTest = () => true,
            TickCountProviderForTest = () => now,
            HidVoiceSearchFallbackDelayMsForTest = 40
        };
        manager.SetReadyForTest();

        int openCount = 0;
        int closeCount = 0;
        manager.SendMicrophoneOpenPacketHandlerForTest = _ =>
        {
            Interlocked.Increment(ref openCount);
            return Task.FromResult(GattCommunicationStatus.Success);
        };
        manager.SendClosePacketHandlerForTest = _ =>
        {
            Interlocked.Increment(ref closeCount);
            return Task.CompletedTask;
        };

        // Remote-initiated AUDIO_START arrives just before the paired HID 0x0221 report.
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x09]);
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);

        now = 1020;
        manager.NotifyHidVoiceSearchFallback(0);

        await Task.Delay(80);
        Assert.Equal(0, Volatile.Read(ref openCount));
        Assert.Equal(0, Volatile.Read(ref closeCount));
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
    }

    [Fact]
    public async Task HidVoiceSearchFallback_WhileStreamingWithoutAtvv_StopsVoiceSession()
    {
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = "G10_REMOTE",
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

        manager.NotifyHidVoiceSearchFallback(0);

        Assert.Equal((byte)5, await closeTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task HidVoiceSearchFallback_NonFallbackRemote_IsNoOp()
    {
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = "Chromecast Remote",
            StartAudioHandlerForTest = () => true,
            HidVoiceSearchFallbackDelayMsForTest = 20
        };
        manager.SetReadyForTest();

        int openCount = 0;
        manager.SendMicrophoneOpenPacketHandlerForTest = _ =>
        {
            Interlocked.Increment(ref openCount);
            return Task.FromResult(GattCommunicationStatus.Success);
        };

        manager.NotifyHidVoiceSearchFallback(0);
        await Task.Delay(60);
        Assert.Equal(0, Volatile.Read(ref openCount));
    }

    [Fact]
    public async Task HidVoiceSearchFallback_CrossSourceDuplicate_AudioStartThenRawInputThenHidReader_StaysStreaming()
    {
        long now = 1000;
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = "G10_REMOTE",
            StartAudioHandlerForTest = () => true,
            TickCountProviderForTest = () => now,
            HidVoiceSearchFallbackDelayMsForTest = 30
        };
        manager.SetReadyForTest();

        int openCount = 0;
        int closeCount = 0;
        manager.SendMicrophoneOpenPacketHandlerForTest = _ =>
        {
            Interlocked.Increment(ref openCount);
            return Task.FromResult(GattCommunicationStatus.Success);
        };
        manager.SendClosePacketHandlerForTest = _ =>
        {
            Interlocked.Increment(ref closeCount);
            return Task.CompletedTask;
        };

        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x01]);
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);

        now = 1010;
        manager.NotifyHidVoiceSearchFallback(0, isDown: true, HidVoiceSearchSource.RawInput);
        now = 1015;
        manager.NotifyHidVoiceSearchFallback(0, isDown: true, HidVoiceSearchSource.HidReader);

        await Task.Delay(80);
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
        Assert.Equal(0, Volatile.Read(ref openCount));
        Assert.Equal(0, Volatile.Read(ref closeCount));
    }

    [Fact]
    public async Task HidVoiceSearchFallback_CrossSourceDuplicate_RawInputThenAudioStartThenHidReader_StaysStreaming()
    {
        long now = 1000;
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = "G10_REMOTE",
            StartAudioHandlerForTest = () => true,
            TickCountProviderForTest = () => now,
            HidVoiceSearchFallbackDelayMsForTest = 30
        };
        manager.SetReadyForTest();

        int openCount = 0;
        int closeCount = 0;
        manager.SendMicrophoneOpenPacketHandlerForTest = _ =>
        {
            Interlocked.Increment(ref openCount);
            return Task.FromResult(GattCommunicationStatus.Success);
        };
        manager.SendClosePacketHandlerForTest = _ =>
        {
            Interlocked.Increment(ref closeCount);
            return Task.CompletedTask;
        };

        manager.NotifyHidVoiceSearchFallback(0, isDown: true, HidVoiceSearchSource.RawInput);
        now = 1010;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x01]);
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);

        now = 1015;
        manager.NotifyHidVoiceSearchFallback(0, isDown: true, HidVoiceSearchSource.HidReader);

        await Task.Delay(80);
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
        Assert.Equal(0, Volatile.Read(ref openCount));
        Assert.Equal(0, Volatile.Read(ref closeCount));
    }

    [Fact]
    public async Task HidVoiceSearchFallback_CrossSourceDuplicate_RawInputThenHidReaderThenAudioStart_StaysStreaming()
    {
        long now = 1000;
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = "G10_REMOTE",
            StartAudioHandlerForTest = () => true,
            TickCountProviderForTest = () => now,
            HidVoiceSearchFallbackDelayMsForTest = 30
        };
        manager.SetReadyForTest();

        int openCount = 0;
        int closeCount = 0;
        manager.SendMicrophoneOpenPacketHandlerForTest = _ =>
        {
            Interlocked.Increment(ref openCount);
            return Task.FromResult(GattCommunicationStatus.Success);
        };
        manager.SendClosePacketHandlerForTest = _ =>
        {
            Interlocked.Increment(ref closeCount);
            return Task.CompletedTask;
        };

        manager.NotifyHidVoiceSearchFallback(0, isDown: true, HidVoiceSearchSource.RawInput);
        now = 1005;
        manager.NotifyHidVoiceSearchFallback(0, isDown: true, HidVoiceSearchSource.HidReader);
        now = 1015;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x01]);
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);

        await Task.Delay(80);
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);
        Assert.Equal(0, Volatile.Read(ref openCount));
        Assert.Equal(0, Volatile.Read(ref closeCount));
    }

    [Fact]
    public async Task HidVoiceSearchFallback_HostMicOpenAnsweredByInteraction03_AllowsFastSecondHidPressToStop()
    {
        long now = 1000;
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = "G10_REMOTE",
            StartAudioHandlerForTest = () => true,
            TickCountProviderForTest = () => now,
            HidVoiceSearchFallbackDelayMsForTest = 20
        };
        manager.SetReadyForTest();

        var openTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendMicrophoneOpenPacketHandlerForTest = packet =>
        {
            openTcs.TrySetResult(packet);
            return Task.FromResult(GattCommunicationStatus.Success);
        };
        var closeTcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendClosePacketHandlerForTest = sessionId =>
        {
            closeTcs.TrySetResult(sessionId);
            return Task.CompletedTask;
        };

        // 1. First HID 0x0221 press + release with no ATVV -> host sends MIC_OPEN (0C 00).
        manager.NotifyHidVoiceSearchFallback(0, isDown: true, HidVoiceSearchSource.RawInput);
        manager.NotifyHidVoiceSearchFallback(0, isDown: true, HidVoiceSearchSource.HidReader);
        now = 1050;
        manager.NotifyHidVoiceSearchFallback(0, isDown: false, HidVoiceSearchSource.RawInput);
        manager.NotifyHidVoiceSearchFallback(0, isDown: false, HidVoiceSearchSource.HidReader);
        Assert.Equal(new byte[] { 0x0C, 0x00 }, await openTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));

        // 2. G10S answers Host MIC_OPEN with AUDIO_START (04 03 02 01).
        now = 1413;
        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, 0x03, 0x02, 0x01]);
        Assert.Equal(BluetoothSessionState.Streaming, manager.SessionStateForTest);

        // 3. Fast second HID-only press within 120ms (even if HidReader arrives first) must stop recording.
        now = 1450;
        manager.NotifyHidVoiceSearchFallback(0, isDown: true, HidVoiceSearchSource.HidReader);
        manager.NotifyHidVoiceSearchFallback(0, isDown: true, HidVoiceSearchSource.RawInput);

        await closeTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void CommonPhraseLayout_AllRemoteModels_RoundTripKeyAssignSaveAndReload()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"rb-g10s-phrases-{Guid.NewGuid():N}");
        string storePath = Path.Combine(tempDir, "common-phrases.json");
        try
        {
            var store = new CommonPhraseStore(storePath);
            string phraseId = store.SavePhrase(new CommonPhrase { Text = "测试常用语", Label = "测试" }, replacingId: null);

            // Verify initial defaults across every model before mutating store bindings.
            foreach (RemoteModelType model in Enum.GetValues<RemoteModelType>())
            {
                if (model == RemoteModelType.Unknown) continue;
                var buttons = CommonPhraseStore.GetButtons(model);
                Assert.NotEmpty(buttons);

                // Base buttons always ship with a default phrase; extra buttons without a
                // declared built-in binding (e.g. Google TV G10 bookmark/settings/channel
                // buttons) intentionally start unassigned because the 12 built-in phrases
                // are fewer than the G10 phrase button count.
                if (CommonPhraseStore.SupportsBaseButtons(model))
                {
                    foreach (var baseButton in CommonPhraseStore.BaseButtons)
                    {
                        Assert.NotNull(store.GetPhrase(baseButton));
                    }
                }

                var defaultPhraseIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var button in buttons)
                {
                    var defaultPhrase = store.GetPhrase(button);
                    if (defaultPhrase is null) continue;
                    Assert.True(defaultPhraseIds.Add(defaultPhrase.Id),
                        $"{model} has duplicate default phrase '{defaultPhrase.Id}' on button {button}");
                }
            }

            foreach (RemoteModelType model in Enum.GetValues<RemoteModelType>())
            {
                if (model == RemoteModelType.Unknown) continue;
                var buttons = CommonPhraseStore.GetButtons(model);
                Assert.NotEmpty(buttons);
                foreach (var button in buttons)
                {
                    string? key = CommonPhraseStore.ToKey(button);
                    Assert.False(string.IsNullOrWhiteSpace(key), $"{model} phrase button {button} is missing PhraseBindingKey");
                    Assert.True(CommonPhraseStore.TryFromKey(key, out var parsed));
                    Assert.Equal(button, parsed);

                    store.Assign(button, phraseId);
                    Assert.Equal(phraseId, store.GetPhrase(button)?.Id);
                }
            }

            Assert.Equal("play_pause", CommonPhraseStore.ToKey(RemoteButton.PlayPause));
            Assert.Contains(RemoteButton.PlayPause, CommonPhraseStore.AllExtraButtons);

            var reloaded = new CommonPhraseStore(storePath);
            foreach (var button in CommonPhraseStore.GetButtons(RemoteModelType.G10SProBT))
            {
                Assert.Equal(phraseId, reloaded.GetPhrase(button)?.Id);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void G10SProBT_CommonPhraseLayout_MatchesPhysicalPositionsAndExcludesHome()
    {
        Assert.True(CommonPhraseStore.SupportsBaseButtons(RemoteModelType.G10SProBT));

        var rows = CommonPhraseStore.GetExtraButtonRows(RemoteModelType.G10SProBT);
        Assert.Equal(4, rows.Count);
        Assert.Equal([null, RemoteButton.Menu], rows[0]);
        Assert.Equal([RemoteButton.PageUp, RemoteButton.VolumeUp], rows[1]);
        Assert.Equal([RemoteButton.PageDown, RemoteButton.VolumeDown], rows[2]);
        Assert.Equal([RemoteButton.Delete, RemoteButton.Mute], rows[3]);

        var buttons = CommonPhraseStore.GetButtons(RemoteModelType.G10SProBT);
        Assert.Equal(
            [RemoteButton.Ok, RemoteButton.Left, RemoteButton.Up, RemoteButton.Right, RemoteButton.Down,
             RemoteButton.Menu, RemoteButton.PageUp, RemoteButton.VolumeUp, RemoteButton.PageDown,
             RemoteButton.VolumeDown, RemoteButton.Delete, RemoteButton.Mute],
            buttons);
        Assert.DoesNotContain(RemoteButton.Home, buttons);

        var routing = new CommonPhraseRouting();
        routing.Open("hid:g10s", buttons);
        Assert.True(routing.Claims(RemoteButton.Menu, "hid:g10s"));

        var insertDecision = routing.Handle(RemoteButton.Menu, isDown: true, "hid:g10s");
        Assert.Equal(CommonPhraseRoutingAction.Insert, insertDecision.Action);
        Assert.Equal(RemoteButton.Menu, insertDecision.Button);

        var releaseDecision = routing.Handle(RemoteButton.Menu, isDown: false, "hid:g10s");
        Assert.Equal(CommonPhraseRoutingAction.Consumed, releaseDecision.Action);
        Assert.False(routing.Claims(RemoteButton.Menu, "hid:g10s"));

        routing.Open("hid:g10s", buttons);
        var closeDecision = routing.Handle(RemoteButton.Back, isDown: true, "hid:g10s");
        Assert.Equal(CommonPhraseRoutingAction.Close, closeDecision.Action);
        Assert.Equal(RemoteButton.Back, closeDecision.Button);
    }

    [Theory]
    [InlineData(110, true, 100)]
    [InlineData(112, true, 100)]
    [InlineData(100, true, 100)]
    [InlineData(85, true, 85)]
    [InlineData(0, true, 0)]
    [InlineData(-1, false, -1)]
    [InlineData(256, false, -1)]
    public void TryNormalizeBatteryLevel_ClampsG10SOver100AndRejectsInvalid(int raw, bool expectedOk, int expectedNormalized)
    {
        Assert.Equal(expectedOk, WinRtBluetoothManager.TryNormalizeBatteryLevel(raw, out int normalized));
        Assert.Equal(expectedNormalized, normalized);
    }

    [Fact]
    public async Task HidVoiceSearchFallback_ReleaseWhileNotReady_ClearsHeldSourceForNextPress()
    {
        long now = 1000;
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = "G10_REMOTE",
            StartAudioHandlerForTest = () => true,
            TickCountProviderForTest = () => now,
            HidVoiceSearchFallbackDelayMsForTest = 20
        };
        manager.SetReadyForTest(true);

        var firstOpenTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondOpenTcs = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        int openCount = 0;
        manager.SendMicrophoneOpenPacketHandlerForTest = packet =>
        {
            if (Interlocked.Increment(ref openCount) == 1)
            {
                firstOpenTcs.TrySetResult(packet);
                // Fail the first open so the session returns to Idle without calling ResetVoiceState().
                return Task.FromResult(GattCommunicationStatus.Unreachable);
            }
            secondOpenTcs.TrySetResult(packet);
            return Task.FromResult(GattCommunicationStatus.Success);
        };

        manager.NotifyHidVoiceSearchFallback(0, isDown: true, HidVoiceSearchSource.HidReader);
        Assert.Equal(new byte[] { 0x0C, 0x00 }, await firstOpenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        for (int i = 0; i < 50 && manager.SessionStateForTest != BluetoothSessionState.Idle; i++)
        {
            await Task.Delay(10);
        }
        Assert.Equal(BluetoothSessionState.Idle, manager.SessionStateForTest);

        // Simulate device readiness flap while releasing the voice key.
        manager.SetReadyForTest(false);
        now = 1050;
        manager.NotifyHidVoiceSearchFallback(0, isDown: false, HidVoiceSearchSource.HidReader);

        // Return to ready beyond the cross-source dedup window; the next press must not be stuck as already held.
        manager.SetReadyForTest(true);
        now = 1500;
        manager.NotifyHidVoiceSearchFallback(0, isDown: true, HidVoiceSearchSource.HidReader);
        Assert.Equal(new byte[] { 0x0C, 0x00 }, await secondOpenTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void Onboarding_VerificationVoicePressHint_UsesTapToggleForG10SAndT1()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"rb-g10s-onb-{Guid.NewGuid():N}");
        string configPath = Path.Combine(tempDir, "config.json");
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            Directory.CreateDirectory(tempDir);
            var config = new ConfigService(configPath);
            using var manager = new WinRtBluetoothManager();
            using var vm = new OnboardingViewModel(config, manager, WizardMode.Full);

            foreach (string lang in new[] { AppLocalization.ChineseCode, AppLocalization.EnglishCode })
            {
                AppLocalization.SetLanguage(lang);
                string expected = AppLocalization.Get("Onboarding_Step7_PressCue_TapToggle");
                Assert.False(string.IsNullOrWhiteSpace(expected));
                Assert.NotEqual("Onboarding_Step7_PressCue_TapToggle", expected);

                vm.SelectedDevice = new RemoteDevice { ModelType = RemoteModelType.G10SProBT };
                Assert.Equal(expected, vm.VerificationVoicePressHint);

                vm.SelectedDevice = new RemoteDevice { ModelType = RemoteModelType.T1Remote };
                Assert.Equal(expected, vm.VerificationVoicePressHint);
            }
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task FlushAudioPipelineForTestAsync_WithRemoveDC_CompletesCleanly()
    {
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = "G10_REMOTE"
        };

        await manager.FlushAudioPipelineForTestAsync(frameSize: 120, gain: 1.0f, removeDC: true);
    }

    [Fact]
    public async Task SecondPressStartSearch_WhileStreamingOnG10S_StopsVoiceSession()
    {
        using var manager = new WinRtBluetoothManager
        {
            ConnectedDeviceNameOverride = "G10_REMOTE",
            StartAudioHandlerForTest = () => true
        };
        manager.SetReadyForTest();
        manager.SetSessionStateForTest(BluetoothSessionState.Streaming, sessionId: 6);

        var closeTcs = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        manager.SendClosePacketHandlerForTest = sessionId =>
        {
            closeTcs.TrySetResult(sessionId);
            return Task.CompletedTask;
        };

        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeStartSearch]);

        Assert.Equal((byte)6, await closeTcs.Task.WaitAsync(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void G10SProBT_CommonPhraseOverlay_RendersRockersCenterMicAndAllExtraButtons()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"rb-g10s-overlay-{Guid.NewGuid():N}");
        Exception? threadError = null;
        var thread = new Thread(() =>
        {
            try
            {
                Directory.CreateDirectory(tempDir);
                var store = new CommonPhraseStore(Path.Combine(tempDir, "phrases.json"));
                var inserted = new List<RemoteButton>();
                var window = new RemoteBuddy.App.Views.CommonPhraseOverlayWindow(
                    RemoteModelType.G10SProBT,
                    store,
                    targetWindowHandle: 0,
                    onInsert: inserted.Add,
                    onCloseRequested: () => { });

                try
                {
                    var extraPanel = Assert.IsType<System.Windows.Controls.StackPanel>(
                        window.FindName("ExtraRowsPanel"));
                    Assert.Equal(3, extraPanel.Children.Count);

                    var topRow = Assert.IsType<System.Windows.Controls.Grid>(extraPanel.Children[0]);
                    var middleGrid = Assert.IsType<System.Windows.Controls.Grid>(extraPanel.Children[1]);
                    var bottomRow = Assert.IsType<System.Windows.Controls.Grid>(extraPanel.Children[2]);

                    // Uniform 2-column horizontal alignment across all rows (no inward pinching).
                    foreach (var row in new[] { topRow, middleGrid, bottomRow })
                    {
                        Assert.Equal(0, row.Margin.Left);
                        Assert.Equal(0, row.Margin.Right);
                        Assert.Equal(3, row.ColumnDefinitions.Count);
                    }

                    Assert.Equal(3, middleGrid.RowDefinitions.Count);
                    Assert.Contains(middleGrid.Children.OfType<System.Windows.Controls.TextBlock>(),
                        tb => tb.Text == "PAGE" && !tb.IsHitTestVisible &&
                              System.Windows.Controls.Grid.GetRow(tb) == 1 &&
                              System.Windows.Controls.Grid.GetColumn(tb) == 0);
                    Assert.Contains(middleGrid.Children.OfType<System.Windows.Controls.TextBlock>(),
                        tb => tb.Text == "VOL" && !tb.IsHitTestVisible &&
                              System.Windows.Controls.Grid.GetRow(tb) == 1 &&
                              System.Windows.Controls.Grid.GetColumn(tb) == 2);
                    Assert.Contains(middleGrid.Children.OfType<System.Windows.Controls.Border>(),
                        border => !border.IsHitTestVisible &&
                                  System.Windows.Controls.Grid.GetRow(border) == 1 &&
                                  System.Windows.Controls.Grid.GetColumnSpan(border) == 3);

                    var extraButtons = EnumerateLogicalTree(extraPanel)
                        .OfType<System.Windows.Controls.Button>()
                        .Where(b => b.Tag is RemoteButton)
                        .ToList();

                    RemoteButton[] expectedButtons =
                    [
                        RemoteButton.Menu,
                        RemoteButton.PageUp,
                        RemoteButton.PageDown,
                        RemoteButton.VolumeUp,
                        RemoteButton.VolumeDown,
                        RemoteButton.Delete,
                        RemoteButton.Mute
                    ];

                    Assert.Equal(expectedButtons.Length, extraButtons.Count);
                    foreach (var expected in expectedButtons)
                    {
                        var button = Assert.Single(extraButtons, b => Equals(b.Tag, expected));
                        Assert.False(string.IsNullOrWhiteSpace(
                            System.Windows.Automation.AutomationProperties.GetName(button)));
                    }

                    extraButtons.Single(b => Equals(b.Tag, RemoteButton.PageUp))
                        .RaiseEvent(new System.Windows.RoutedEventArgs(
                            System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    extraButtons.Single(b => Equals(b.Tag, RemoteButton.VolumeDown))
                        .RaiseEvent(new System.Windows.RoutedEventArgs(
                            System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

                    Assert.Equal([RemoteButton.PageUp, RemoteButton.VolumeDown], inserted);

                    // Rebinding to another remote model replaces the G10S layout cleanly.
                    window.BindContent(RemoteModelType.GoogleG9N9N, store, targetWindowHandle: 0);
                    Assert.Equal(3, extraPanel.Children.Count);
                    var reboundElements = EnumerateLogicalTree(extraPanel).ToList();
                    Assert.DoesNotContain(reboundElements.OfType<System.Windows.Controls.TextBlock>(),
                        tb => tb.Text is "PAGE" or "VOL");
                }
                finally
                {
                    window.Close();
                }
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, recursive: true); } catch { }
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadError != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(threadError).Throw();
        }

        static IEnumerable<System.Windows.DependencyObject> EnumerateLogicalTree(System.Windows.DependencyObject root)
        {
            foreach (object child in System.Windows.LogicalTreeHelper.GetChildren(root))
            {
                if (child is not System.Windows.DependencyObject dep) continue;
                yield return dep;
                foreach (var descendant in EnumerateLogicalTree(dep))
                {
                    yield return descendant;
                }
            }
        }
    }
}
