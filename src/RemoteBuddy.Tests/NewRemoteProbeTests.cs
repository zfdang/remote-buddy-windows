// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.Converters;
using RemoteBuddy.App.Resources;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.App.Views;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Protocols;
using RemoteBuddy.Platform.Windows.Input;
using Xunit;

namespace RemoteBuddy.Tests;

public class NewRemoteProbeTests
{
    private sealed class FakeNewRemoteProbeBackend : INewRemoteProbeBackend
    {
        public bool IsAdministrator { get; set; } = true;
        public bool BluetoothAvailable { get; set; } = true;
        public List<NewRemoteProbeBleCandidate> BleCandidates { get; } = [];
        public List<NewRemoteProbeHidCandidate> HidCandidates { get; } = [];
        public NewRemoteProbeBleResult? NextBleResult { get; set; }
        public NewRemoteProbeWudfHookSummary? NextWudfHookSummary { get; set; }
        public int StartHidCaptureCalls { get; private set; }
        public int StartWudfHookCalls { get; private set; }
        public int StopWudfHookCalls { get; private set; }
        public int StopHidCalls { get; private set; }
        public int StopAllCalls { get; private set; }
        public int StopVoiceCalls { get; private set; }
        public bool LastStopVoiceMicClose { get; private set; }
        public byte LastStopVoiceSessionId { get; private set; }

        public Action<NewRemoteProbeWudfHookEvent>? WudfHookEventEmitter { get; private set; }
        public Action<NewRemoteProbeWudfHookSummary>? WudfHookSummaryUpdater { get; private set; }
        public Action<string, byte[]>? VoiceAudioEmitter { get; private set; }
        public Action<NewRemoteProbeVoicePacketEvent>? VoiceControlEmitter { get; private set; }
        public Action<byte[]>? VoiceFrameEmitter { get; private set; }
        public Action<string>? VoiceMicOpenEmitter { get; private set; }

        public Task<bool> IsBluetoothAvailableAsync(CancellationToken ct = default) => Task.FromResult(BluetoothAvailable);
        public Task<IReadOnlyList<NewRemoteProbeBleCandidate>> DiscoverBleCandidatesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<NewRemoteProbeBleCandidate>>(BleCandidates.ToList());
        public IReadOnlyList<NewRemoteProbeHidCandidate> DiscoverHidCandidates() => HidCandidates.ToList();

        public Task<NewRemoteProbeBleResult> ProbeBluetoothAsync(NewRemoteProbeBleCandidate candidate, Action<string> log, CancellationToken ct = default)
        {
            log($"Fake BLE probe for {candidate.Name}");
            return Task.FromResult(NextBleResult ?? new NewRemoteProbeBleResult(
                true,
                null,
                new NewRemoteProbeDeviceMetadata { BleName = candidate.Name, BluetoothAddress = candidate.BluetoothAddress },
                [],
                new NewRemoteProbeAtvvSummary(),
                null,
                null,
                null));
        }

        public Task<(bool Started, string? ErrorMessage)> StartHidCaptureAsync(
            NewRemoteProbeHidCandidate candidate,
            nint windowHandle,
            Action<NewRemoteProbeHidEventSample> onHidEvent,
            Action<string> log)
        {
            StartHidCaptureCalls++;
            log("Fake HID started");
            return Task.FromResult<(bool, string?)>((true, null));
        }

        public void ProcessRawInput(nint lParam) { }
        public void StopHidCapture(nint windowHandle) => StopHidCalls++;

        public Task<NewRemoteProbeWudfHookSummary> StartWudfHookCaptureAsync(
            NewRemoteProbeBleCandidate? bleCandidate,
            NewRemoteProbeHidCandidate? hidCandidate,
            Action<NewRemoteProbeWudfHookEvent> onHookEvent,
            Action<NewRemoteProbeWudfHookSummary> onSummaryUpdated,
            Action<string> log)
        {
            StartWudfHookCalls++;
            WudfHookEventEmitter = onHookEvent;
            WudfHookSummaryUpdater = onSummaryUpdated;
            log("Fake WUDF hook started");
            return Task.FromResult(NextWudfHookSummary ?? new NewRemoteProbeWudfHookSummary
            {
                Attempted = true,
                Connected = true,
                HostPid = 4321,
                SourceKey = "112233445566",
                ExclusiveSourceVerified = true,
                GadgetVersion = "17.15.3",
                HidOverGattSha256 = "abcdef1234567890",
                HidOverGattLayoutMatched = true,
                HidOverGattBuildVersion = "10.0.26100.1",
                Status = "connected"
            });
        }

        public void StopWudfHookCapture() => StopWudfHookCalls++;
        public bool RestartAsAdministrator() => false;
        public void OpenBluetoothSettings() { }

        public Task StartVoiceCaptureAsync(
            NewRemoteProbeVoiceTestMode mode,
            Action<NewRemoteProbeVoicePacketEvent> onControlPacket,
            Action<string, byte[]> onAudioPacket,
            Action<string> onHostMicOpenSent,
            Action<byte[]> onObservedControlFrame,
            Action<string> log,
            CancellationToken ct = default)
        {
            VoiceControlEmitter = onControlPacket;
            VoiceAudioEmitter = onAudioPacket;
            VoiceMicOpenEmitter = onHostMicOpenSent;
            VoiceFrameEmitter = onObservedControlFrame;
            if (mode == NewRemoteProbeVoiceTestMode.HostInitiatedMicOpen)
            {
                onHostMicOpenSent("host_initiated_directly");
            }
            return Task.CompletedTask;
        }

        public Task StopVoiceCaptureAsync(
            bool shouldSendMicClose,
            byte sessionId,
            Action<NewRemoteProbeVoicePacketEvent> onControlPacket,
            Action<string> log)
        {
            StopVoiceCalls++;
            LastStopVoiceMicClose = shouldSendMicClose;
            LastStopVoiceSessionId = sessionId;
            return Task.CompletedTask;
        }

        public void StopAll() => StopAllCalls++;
        public void Dispose() { }
    }

    [Fact]
    public void VoiceAttemptTracksSessionIdsAndEvaluatesBasis()
    {
        var tap = new NewRemoteProbeVoiceModeAttempt(NewRemoteProbeVoiceTestMode.TapMode, tested: true)
        {
            HostSentMicOpen = true,
            HostMicOpenTrigger = "on_0x08_start_search"
        };
        tap.RecordObservedControlFrame([0x04, 0x03, 0x02, 0x48]);
        tap.RecordObservedControlFrame([0x04, 0x00, 0x02, 0x00]);
        tap.RecordObservedControlFrame([0x00, 0x02]);
        tap.AudioStreamStats.RecordPacket("AB5E0003", new byte[160], 100);
        tap.AudioStreamStats.RecordPacket("AB5E0003", new byte[160], 123);
        tap.EvaluateResult();

        Assert.Equal([0x48, 0x00], tap.ObservedSessionIds);
        Assert.Equal((byte)0x00, tap.LatestObservedSessionId);
        Assert.True(tap.DeviceSentAudioStop);
        Assert.False(tap.ShouldSendMicrophoneClose);
        Assert.Equal(NewRemoteProbeVoiceModeResult.StopsImmediately, tap.Result);
        Assert.Equal("tap_stream_lt_900ms_device_sent_audio_stop", tap.EvaluationReason);

        var sustainedTap = new NewRemoteProbeVoiceModeAttempt(NewRemoteProbeVoiceTestMode.TapMode, tested: true);
        sustainedTap.AudioStreamStats.RecordPacket("AB5E0003", [0x11, 0x22], 100);
        sustainedTap.AudioStreamStats.RecordPacket("AB5E0003", [0x22, 0x33], 350);
        sustainedTap.AudioStreamStats.RecordPacket("AB5E0003", [0x33, 0x44], 600);
        sustainedTap.AudioStreamStats.RecordPacket("AB5E0003", [0x44, 0x55], 850);
        sustainedTap.AudioStreamStats.RecordPacket("AB5E0003", [0x55, 0x66], 1100);
        sustainedTap.EvaluateResult();
        Assert.Equal(1000, sustainedTap.AudioStreamStats.MaxContinuousStreamDurationMilliseconds);
        Assert.True(sustainedTap.ShouldSendMicrophoneClose);
        Assert.Equal(NewRemoteProbeVoiceModeResult.Supported, sustainedTap.Result);
        Assert.Equal("tap_stream_ge_900ms_no_device_audio_stop", sustainedTap.EvaluationReason);

        var hold = new NewRemoteProbeVoiceModeAttempt(NewRemoteProbeVoiceTestMode.HoldMode, tested: true);
        hold.RecordObservedControlFrame([0x04, 0x03, 0x02, 0x2A]);
        hold.AudioStreamStats.RecordPacket("AB5E0003", [0x55], 200);
        hold.EvaluateResult();
        Assert.Equal((byte)0x2A, hold.LatestObservedSessionId);
        Assert.True(hold.ShouldSendMicrophoneClose);
        Assert.Equal(NewRemoteProbeVoiceModeResult.Supported, hold.Result);
        Assert.Equal("hold_audio_received_no_device_audio_stop", hold.EvaluationReason);

        var controlOnly = new NewRemoteProbeVoiceModeAttempt(NewRemoteProbeVoiceTestMode.TapMode, tested: true);
        controlOnly.ControlEvents.Add(new NewRemoteProbeVoicePacketEvent(50, "rx", "AB5E0004", 1, "08"));
        controlOnly.EvaluateResult();
        Assert.Equal(NewRemoteProbeVoiceModeResult.ControlOnlyNoAudio, controlOnly.Result);
        Assert.Equal("inbound_control_or_hid_without_audio", controlOnly.EvaluationReason);

        var silent = new NewRemoteProbeVoiceModeAttempt(NewRemoteProbeVoiceTestMode.HoldMode, tested: true);
        silent.EvaluateResult();
        Assert.False(silent.ShouldSendMicrophoneClose);
        Assert.Equal(NewRemoteProbeVoiceModeResult.NoSignal, silent.Result);
        Assert.Equal("no_inbound_signal", silent.EvaluationReason);
    }

    [Fact]
    public void TapModeEvaluatesContinuousBurstsAndDoesNotMisclassifyDoubleTap()
    {
        // Case A: Real G9N9N double-tap reproduction (~2.6s total span across two stopped short taps)
        var doubleTap = new NewRemoteProbeVoiceModeAttempt(NewRemoteProbeVoiceTestMode.TapMode, tested: true)
        {
            HostSentMicOpen = true,
            HostMicOpenTrigger = "on_0x08_start_search"
        };
        doubleTap.RecordObservedControlFrame([0x04, 0x03, 0x02, 0x09]);
        doubleTap.AudioStreamStats.RecordPacket("AB5E0003", new byte[160], 1312);
        doubleTap.AudioStreamStats.RecordPacket("AB5E0003", new byte[160], 1328);
        doubleTap.RecordObservedControlFrame([0x00, 0x02]);
        doubleTap.RecordObservedControlFrame([0x04, 0x03, 0x02, 0x00]);
        doubleTap.AudioStreamStats.RecordPacket("AB5E0003", new byte[160], 3984);
        doubleTap.AudioStreamStats.RecordPacket("AB5E0003", new byte[160], 4000);
        doubleTap.RecordObservedControlFrame([0x00, 0x02]);
        doubleTap.EvaluateResult();

        Assert.Equal(2688, doubleTap.AudioStreamStats.StreamDurationMilliseconds);
        Assert.Equal(16, doubleTap.AudioStreamStats.MaxContinuousStreamDurationMilliseconds);
        Assert.Equal(NewRemoteProbeVoiceModeResult.StopsImmediately, doubleTap.Result);
        Assert.Equal("tap_stream_lt_900ms_device_sent_audio_stop", doubleTap.EvaluationReason);

        string rendered = new NewRemoteProbeReport { TapVoiceAttempt = doubleTap }.RenderLogText();
        Assert.Contains("audio_max_burst_ms=16", rendered);

        // Case B: Silent gap > 500ms without AUDIO_STOP splits continuous bursts
        var gapSplit = new NewRemoteProbeVoiceModeAttempt(NewRemoteProbeVoiceTestMode.TapMode, tested: true);
        gapSplit.AudioStreamStats.RecordPacket("AB5E0003", new byte[160], 100);
        gapSplit.AudioStreamStats.RecordPacket("AB5E0003", new byte[160], 120);
        gapSplit.AudioStreamStats.RecordPacket("AB5E0003", new byte[160], 1200);
        gapSplit.AudioStreamStats.RecordPacket("AB5E0003", new byte[160], 1220);
        gapSplit.EvaluateResult();

        Assert.Equal(20, gapSplit.AudioStreamStats.MaxContinuousStreamDurationMilliseconds);
        Assert.Equal(NewRemoteProbeVoiceModeResult.StopsImmediately, gapSplit.Result);

        // Case C: AUDIO_STOP splits two bursts even when gap < 500ms
        var stopSplit = new NewRemoteProbeVoiceModeAttempt(NewRemoteProbeVoiceTestMode.TapMode, tested: true);
        stopSplit.AudioStreamStats.RecordPacket("AB5E0003", new byte[160], 100);
        stopSplit.AudioStreamStats.RecordPacket("AB5E0003", new byte[160], 400);
        stopSplit.RecordObservedControlFrame([0x00, 0x02]);
        stopSplit.AudioStreamStats.RecordPacket("AB5E0003", new byte[160], 600);
        stopSplit.AudioStreamStats.RecordPacket("AB5E0003", new byte[160], 1100);
        stopSplit.EvaluateResult();

        Assert.Equal(500, stopSplit.AudioStreamStats.MaxContinuousStreamDurationMilliseconds);
        Assert.Equal(NewRemoteProbeVoiceModeResult.StopsImmediately, stopSplit.Result);
    }

    [Fact]
    public void HostInitiatedMicOpenNeverMarksSupportedWithoutHostSentCommand()
    {
        var withoutSend = new NewRemoteProbeVoiceModeAttempt(NewRemoteProbeVoiceTestMode.HostInitiatedMicOpen, tested: true)
        {
            HostSentMicOpen = false
        };
        withoutSend.AudioStreamStats.RecordPacket("AB5E0003", [0x55], 200);
        withoutSend.EvaluateResult();
        Assert.Equal(NewRemoteProbeVoiceModeResult.NoSignal, withoutSend.Result);
        Assert.Equal("host_mic_open_sent=false_unexpected_audio_ignored", withoutSend.EvaluationReason);

        var withoutSendOrAudio = new NewRemoteProbeVoiceModeAttempt(NewRemoteProbeVoiceTestMode.HostInitiatedMicOpen, tested: true)
        {
            HostSentMicOpen = false
        };
        withoutSendOrAudio.EvaluateResult();
        Assert.False(withoutSendOrAudio.ShouldSendMicrophoneClose);
        Assert.Equal(NewRemoteProbeVoiceModeResult.NoSignal, withoutSendOrAudio.Result);
        Assert.Equal("host_mic_open_sent=false", withoutSendOrAudio.EvaluationReason);

        var withSend = new NewRemoteProbeVoiceModeAttempt(NewRemoteProbeVoiceTestMode.HostInitiatedMicOpen, tested: true)
        {
            HostSentMicOpen = true,
            HostMicOpenTrigger = "host_initiated_directly"
        };
        withSend.RecordObservedControlFrame([0x04, 0x00, 0x02, 0x07]);
        withSend.AudioStreamStats.RecordPacket("AB5E0003", [0x66], 250);
        withSend.EvaluateResult();
        Assert.Equal(NewRemoteProbeVoiceModeResult.Supported, withSend.Result);
        Assert.Equal((byte)0x07, withSend.LatestObservedSessionId);
        Assert.True(withSend.ShouldSendMicrophoneClose);
    }

    [Fact]
    public void VoiceNotificationClassifierRedactsUnknownCharacteristicsAndNeverExportsAudioBytes()
    {
        Assert.Equal(
            NewRemoteProbeVoiceNotificationClassification.AtvvControl,
            NewRemoteProbeVoiceNotificationClassifier.Classify(ATVVProtocol.ControlUuid.ToString()));
        Assert.Equal(
            NewRemoteProbeVoiceNotificationClassification.AtvvAudio,
            NewRemoteProbeVoiceNotificationClassifier.Classify(ATVVProtocol.AudioUuid.ToString()));
        Assert.Equal(
            NewRemoteProbeVoiceNotificationClassification.UnknownCharacteristicNotify,
            NewRemoteProbeVoiceNotificationClassifier.Classify("FF03"));

        var hold = new NewRemoteProbeVoiceModeAttempt(NewRemoteProbeVoiceTestMode.HoldMode, tested: true);
        hold.AudioStreamStats.RecordPacket("AB5E0003", [0xDE, 0xAD, 0xBE, 0xEF, 0x12, 0x34], 100);
        hold.AudioStreamStats.RecordPacket("AB5E0003", [0x11, 0x22, 0x33, 0x44, 0x55], 120);
        hold.AudioStreamStats.RecordPacket("AB5E0003", [0x99, 0x88, 0x77, 0x66, 0x55], 140);
        hold.ControlEvents.Add(new NewRemoteProbeVoicePacketEvent(
            120,
            "rx",
            "FF03",
            12,
            null,
            NewRemoteProbeVoiceNotificationClassification.UnknownCharacteristicNotify.ToLogValue()));
        hold.EvaluateResult();

        var report = new NewRemoteProbeReport
        {
            GeneratedAt = DateTimeOffset.FromUnixTimeSeconds(1_764_926_400),
            AppVersion = "v26.12.05.1120",
            WindowsVersion = "Windows 11",
            Architecture = "x64",
            UserBrandName = "Unknown",
            UserModelLabel = "X1",
            BleMetadata = new NewRemoteProbeDeviceMetadata { BleName = "Unknown Remote" },
            HoldVoiceAttempt = hold
        };

        string logText = report.RenderLogText();
        Assert.Contains("audio_header_prefixes=6B: DE AD BE EF | 5B: 11 22 33 44", logText);
        Assert.DoesNotContain("99 88 77 66", logText);
        Assert.Contains("GATT +120ms RX uuid=FF03 bytes=12 classification=unknown_characteristic_notify payload=redacted", logText);
    }

    [Fact]
    public void WudfHookEventAllZeroReleaseDoesNotMarkButtonCaptured()
    {
        var zeroHogpRelease = new NewRemoteProbeWudfHookEvent(100, "hogp_report", 8, "00 00 00 00 00 00 00 00");
        Assert.True(zeroHogpRelease.IsAllZeroRelease);
        Assert.False(zeroHogpRelease.ShouldMarkButtonCaptured);

        var hogpPress = new NewRemoteProbeWudfHookEvent(110, "hogp_report", 8, "0A 00 00 00 00 00 00 00");
        Assert.False(hogpPress.IsAllZeroRelease);
        Assert.True(hogpPress.ShouldMarkButtonCaptured);

        var zeroKbRelease = new NewRemoteProbeWudfHookEvent(120, "keyboard_report", 8, "00 00 00 00 00 00 00 00");
        Assert.True(zeroKbRelease.IsAllZeroRelease);
        Assert.False(zeroKbRelease.ShouldMarkButtonCaptured);

        var kbPress = new NewRemoteProbeWudfHookEvent(130, "keyboard_report", 8, "00 00 3E 00 00 00 00 00");
        Assert.False(kbPress.IsAllZeroRelease);
        Assert.True(kbPress.ShouldMarkButtonCaptured);

        var zeroConsumerRelease = new NewRemoteProbeWudfHookEvent(140, "consumer_report", 3, "02 00 00");
        Assert.True(zeroConsumerRelease.IsAllZeroRelease);
        Assert.False(zeroConsumerRelease.ShouldMarkButtonCaptured);

        var consumerPress = new NewRemoteProbeWudfHookEvent(150, "consumer_report", 3, "02 23 02");
        Assert.False(consumerPress.IsAllZeroRelease);
        Assert.True(consumerPress.ShouldMarkButtonCaptured);
    }

    [Fact]
    public void HidEventAllZeroReleaseDoesNotMarkButtonCaptured()
    {
        var keyDown = new NewRemoteProbeHidEventSample(10, "raw_input", "keyboard", 0xFF, VirtualKey: 0x0D, IsKeyDown: true, KeyName: "Enter");
        Assert.False(keyDown.IsAllZeroRelease);
        Assert.True(keyDown.ShouldMarkButtonCaptured);

        var keyUp = new NewRemoteProbeHidEventSample(20, "raw_input", "keyboard", 0xFF, VirtualKey: 0x0D, IsKeyDown: false, KeyName: "Enter");
        Assert.True(keyUp.IsAllZeroRelease);
        Assert.False(keyUp.ShouldMarkButtonCaptured);

        var zeroNoId = new NewRemoteProbeHidEventSample(30, "direct_hid", "report", 0, 4, "00 00 00 00");
        Assert.True(zeroNoId.IsAllZeroRelease);
        Assert.False(zeroNoId.ShouldMarkButtonCaptured);

        var zeroWithReportId = new NewRemoteProbeHidEventSample(40, "direct_hid", "report", 1, 3, "01 00 00");
        Assert.True(zeroWithReportId.IsAllZeroRelease);
        Assert.False(zeroWithReportId.ShouldMarkButtonCaptured);

        var pressWithReportId = new NewRemoteProbeHidEventSample(50, "direct_hid", "report", 1, 3, "01 0C 00");
        Assert.False(pressWithReportId.IsAllZeroRelease);
        Assert.True(pressWithReportId.ShouldMarkButtonCaptured);
    }

    [Fact]
    public void VoiceMicOpenProbe_GetFallbackCandidates_ExcludesPrimaryPayload()
    {
        byte[] v10Htt = [ATVVProtocol.OpcodeMicrophoneOpen, 0x03];
        var fallbacksFromHtt = NewRemoteProbeVoiceMicOpenProbe.GetFallbackCandidates(0x0100, 0x02, v10Htt);
        Assert.Equal(["legacy_codec_explicit", "v10_mode_ptt"], fallbacksFromHtt.Select(c => c.Label).ToArray());
        Assert.Equal(new byte[] { 0x0C, 0x00, 0x02 }, fallbacksFromHtt[0].Payload);
        Assert.Equal(new byte[] { 0x0C, 0x01 }, fallbacksFromHtt[1].Payload);

        byte[] legacy = [ATVVProtocol.OpcodeMicrophoneOpen, 0x00, 0x02];
        var fallbacksFromLegacy = NewRemoteProbeVoiceMicOpenProbe.GetFallbackCandidates(0x0004, 0x02, legacy);
        Assert.Equal(["v10_mode_htt", "v10_mode_ptt"], fallbacksFromLegacy.Select(c => c.Label).ToArray());
    }

    [Fact]
    public async Task ProbeViewModel_IgnoresAllZeroHidReleaseForStandardAndFreeformButtons()
    {
        var backend = new FakeNewRemoteProbeBackend();
        var ble = new NewRemoteProbeBleCandidate("ble-1", 0x112233445566, "Test Remote", true, null, []);
        var hid = new NewRemoteProbeHidCandidate("hid-1", "Test Remote", 0x18D1, 0x9451, 0x0110, 0x112233445566, null, "Bluetooth Low Energy", []);
        backend.BleCandidates.Add(ble);
        backend.HidCandidates.Add(hid);

        using var vm = new NewRemoteProbeViewModel(backend, "v26.12.05.1", "x64");
        await vm.StartSessionAsync();
        await vm.NextStepAsync(); // ProbeBluetooth
        await vm.NextStepAsync(); // CaptureStandardButtons

        vm.HandleHidSample(new NewRemoteProbeHidEventSample(10, "direct_hid", "report", 1, 3, "01 00 00"));
        Assert.Single(vm.StandardButtonItems[0].Record.HidEvents);
        Assert.Equal(NewRemoteProbeButtonStatus.Pending, vm.StandardButtonItems[0].Status);

        vm.HandleHidSample(new NewRemoteProbeHidEventSample(20, "direct_hid", "report", 1, 3, "01 41 00"));
        Assert.Equal(NewRemoteProbeButtonStatus.Captured, vm.StandardButtonItems[0].Status);

        foreach (var item in vm.StandardButtonItems.Skip(1))
        {
            vm.SelectButton(item);
            vm.MarkActiveButtonNotPresent();
        }

        await vm.NextStepAsync(); // CaptureCustomButtons
        vm.BeginFreeformCapture();
        vm.FreeformButtonLabel = "ReleaseOnly";
        vm.HandleHidSample(new NewRemoteProbeHidEventSample(30, "direct_hid", "report", 1, 3, "01 00 00"));
        vm.CommitFreeformButton();
        Assert.Single(vm.CustomButtonItems);
        Assert.Equal(NewRemoteProbeButtonStatus.NoEvent, vm.CustomButtonItems[0].Status);

        vm.BeginFreeformCapture();
        vm.FreeformButtonLabel = "ValidPress";
        vm.HandleHidSample(new NewRemoteProbeHidEventSample(40, "direct_hid", "report", 1, 3, "01 22 00"));
        vm.CommitFreeformButton();
        Assert.Equal(2, vm.CustomButtonItems.Count);
        Assert.Equal(NewRemoteProbeButtonStatus.Captured, vm.CustomButtonItems[1].Status);
    }

    [Fact]
    public void CandidateMatcherPrefersAddressThenContainerThenExactThenPartialThenSingleFallback()
    {
        var cid = Guid.NewGuid();
        var ble = new NewRemoteProbeBleCandidate("ble-1", 0x112233445566, "Google TV Remote", true, cid, []);

        var other = new NewRemoteProbeHidCandidate("other", "Magic Keyboard", 0x05AC, 0x0267, null, 0xAABBCCDDEEFF, Guid.NewGuid(), "BLE", []);
        var byPartial = new NewRemoteProbeHidCandidate("partial", "Google TV Remote (GY3LE)", 0x18D1, 0x9451, 0x0110, 0, null, "BLE", []);
        var byExact = new NewRemoteProbeHidCandidate("exact", "google tv remote", 0x18D1, 0x9451, 0x0110, 0, null, "BLE", []);
        var byContainer = new NewRemoteProbeHidCandidate("cid", "Unrelated Name", 0x18D1, 0x9451, 0x0110, 0, cid, "BLE", []);
        var byAddress = new NewRemoteProbeHidCandidate("addr", "Another Name", 0x18D1, 0x9451, 0x0110, 0x112233445566, null, "BLE", []);

        Assert.Equal("addr", NewRemoteProbeCandidateMatcher.BestHidMatch(ble, [other, byPartial, byExact, byContainer, byAddress])?.Id);
        Assert.Equal("cid", NewRemoteProbeCandidateMatcher.BestHidMatch(ble, [other, byPartial, byExact, byContainer])?.Id);
        Assert.Equal("exact", NewRemoteProbeCandidateMatcher.BestHidMatch(ble, [other, byPartial, byExact])?.Id);
        Assert.Equal("partial", NewRemoteProbeCandidateMatcher.BestHidMatch(ble, [other, byPartial])?.Id);
        Assert.Equal("other", NewRemoteProbeCandidateMatcher.BestHidMatch(ble, [other])?.Id);

        var other2 = new NewRemoteProbeHidCandidate("other-2", "Trackpad", 0x05AC, 0x0265, null, 0, null, "BLE", []);
        Assert.Null(NewRemoteProbeCandidateMatcher.BestHidMatch(ble, [other, other2]));
    }

    [Fact]
    public void ReportSanitizesFilenameAndPrefillsGitHubIssueTitleAndBody()
    {
        var tap = new NewRemoteProbeVoiceModeAttempt(NewRemoteProbeVoiceTestMode.TapMode, tested: true)
        {
            HostSentMicOpen = true,
            HostMicOpenTrigger = "on_0x08_start_search"
        };
        tap.RecordObservedControlFrame([0x04, 0x03, 0x02, 0x19]);
        tap.RecordObservedControlFrame([0x00, 0x02]);
        tap.AudioStreamStats.RecordPacket("AB5E0003", [0x77, 0x77, 0x01, 0x02, 0x03], 100);
        tap.AudioStreamStats.RecordPacket("AB5E0003", [0x88, 0x88, 0x04, 0x05, 0x06], 130);
        tap.EvaluateResult();

        var hookSummary = new NewRemoteProbeWudfHookSummary
        {
            Attempted = true,
            Connected = true,
            HostPid = 4321,
            SourceKey = "112233445566",
            ExclusiveSourceVerified = true,
            GadgetVersion = "17.15.3",
            HidOverGattSha256 = "abcdef1234567890",
            HidOverGattLayoutMatched = true,
            HidOverGattBuildVersion = "10.0.26100.1",
            Status = "connected"
        };
        hookSummary.ReportKindCounts["hogp_report"] = 2;
        hookSummary.HogpReportLengthCounts[8] = 2;

        var report = new NewRemoteProbeReport
        {
            GeneratedAt = DateTimeOffset.FromUnixTimeSeconds(1_764_926_400),
            AppVersion = "v26.12.05.1120",
            WindowsVersion = "Microsoft Windows NT 10.0.26100.0",
            Architecture = "x64",
            IsAdministrator = true,
            UserBrandName = "Google TV",
            UserModelLabel = "GY3LE",
            UserNotes = "Testing streamer remote",
            BleMetadata = new NewRemoteProbeDeviceMetadata
            {
                BleName = "Google/TV:Remote*?",
                ManufacturerName = "Google Inc.",
                FirmwareRevision = "V3.4.2.1",
                PnpVid = "18D1",
                PnpPid = "9451"
            },
            Atvv = new NewRemoteProbeAtvvSummary
            {
                ServiceDetected = true,
                TransmitCharacteristicFound = true,
                AudioCharacteristicFound = true,
                ControlCharacteristicFound = true,
                ParsedVersion = "1.0",
                ParsedCodecsHex = "0x02",
                ParsedInteractionHex = "0x03",
                ParsedFrameSize = 160,
                ParsedSampleRateHz = 16000
            },
            WudfHook = hookSummary,
            ButtonRecords =
            [
                new NewRemoteProbeButtonRecord(
                    NewRemoteProbeButtonSlot.Ok,
                    NewRemoteProbeButtonStatus.Captured,
                    wudfHookEvents: [new NewRemoteProbeWudfHookEvent(42, "hogp_report", 8, "0A 00 00 00 00 00 00 00")]),
                new NewRemoteProbeButtonRecord(NewRemoteProbeButtonSlot.Menu, NewRemoteProbeButtonStatus.NotPresent),
                new NewRemoteProbeButtonRecord("c1", "YouTube", NewRemoteProbeButtonStatus.Captured)
            ],
            TapVoiceAttempt = tap,
            ProbeLogLines = ["+10ms BLE connected"]
        };

        Assert.Equal("remote-buddy-probe-18D1_9451-20251205-092000.log", report.SuggestedFilename);
        Assert.Equal("[New Remote]: Google TV GY3LE (18D1:9451)", report.SuggestedIssueTitle);
        Assert.StartsWith("https://github.com/zfdang/remote-buddy-windows/issues/new?", report.GithubNewIssueUrl);
        Assert.Contains("Google%20TV%20GY3LE", report.GithubNewIssueUrl);
        Assert.True(report.SuggestedIssueBody.Length <= 1820);

        string logText = report.RenderLogText();
        Assert.Contains("probe_schema=2", logText);
        Assert.Contains("platform=windows", logText);
        Assert.Contains("[WUDF_HOOK]", logText);
        Assert.Contains("host_pid=4321", logText);
        Assert.Contains("WUDF_HOOK +42ms kind=hogp_report bytes=8 intercepted=false hex=0A 00 00 00 00 00 00 00", logText);
        Assert.Contains("status=not_present", logText);
        Assert.DoesNotContain("status=skipped", logText);
        Assert.Contains("result_basis=tap_stream_lt_900ms_device_sent_audio_stop", logText);
        Assert.Contains("host_sent_mic_open=true host_mic_open_trigger=on_0x08_start_search device_sent_audio_stop=true", logText);
        Assert.Contains("observed_session_ids=0x19", logText);
        Assert.Contains("BUTTON id=YouTube status=captured", logText);
        Assert.Contains("audio_header_prefixes=5B: 77 77 01 02 | 5B: 88 88 04 05", logText);
    }

    [Fact]
    public async Task ProbeViewModel_DrivesWorkflowRecordsWudfHookEventsAndStopsOnReview()
    {
        var backend = new FakeNewRemoteProbeBackend();
        var ble = new NewRemoteProbeBleCandidate("ble-1", 0x112233445566, "Test Remote", true, null, []);
        var hid = new NewRemoteProbeHidCandidate("hid-1", "Test Remote", 0x18D1, 0x9451, 0x0110, 0x112233445566, null, "Bluetooth Low Energy", []);
        backend.BleCandidates.Add(ble);
        backend.HidCandidates.Add(hid);

        string? copiedText = null;
        string? openedUrl = null;
        using var vm = new NewRemoteProbeViewModel(
            backend,
            "v26.12.05.1",
            "x64",
            clipboardWriter: text => { copiedText = text; return true; },
            openUrlAction: url => openedUrl = url);

        Assert.False(vm.CanProceed);
        await vm.StartSessionAsync();
        Assert.Same(ble, vm.SelectedBleCandidate);
        Assert.Same(hid, vm.SelectedHidCandidate);
        Assert.True(vm.CanProceed);

        await vm.NextStepAsync();
        Assert.Equal(NewRemoteProbeStep.ProbeBluetooth, vm.CurrentStep);
        Assert.True(vm.CanProceed);

        await vm.NextStepAsync();
        Assert.Equal(NewRemoteProbeStep.CaptureStandardButtons, vm.CurrentStep);
        Assert.False(vm.CanProceed);
        Assert.Equal(1, backend.StartWudfHookCalls);
        Assert.True(vm.WudfHookSummary.Connected);
        Assert.False(string.IsNullOrWhiteSpace(vm.WudfHookStatusDisplay));

        // Simulate capturing OK via HID + WudfHook, verify ClearActiveButton clears both
        vm.HandleHidSample(new NewRemoteProbeHidEventSample(10, "direct_hid", "report", 1, 2, "0C 00"));
        vm.HandleWudfHookEvent(new NewRemoteProbeWudfHookEvent(25, "hogp_report", 8, "01 00 00 00 00 00 00 00"));
        Assert.Equal(NewRemoteProbeButtonStatus.Captured, vm.StandardButtonItems[0].Status);
        Assert.Single(vm.StandardButtonItems[0].Record.WudfHookEvents);

        vm.ClearActiveButton();
        Assert.Equal(NewRemoteProbeButtonStatus.Pending, vm.StandardButtonItems[0].Status);
        Assert.Empty(vm.StandardButtonItems[0].Record.HidEvents);
        Assert.Empty(vm.StandardButtonItems[0].Record.WudfHookEvents);

        // Capture OK via WudfHook alone
        vm.HandleWudfHookEvent(new NewRemoteProbeWudfHookEvent(30, "keyboard_report", 8, "00 00 28 00 00 00 00 00"));
        Assert.Equal(NewRemoteProbeButtonStatus.Captured, vm.StandardButtonItems[0].Status);

        // Resolve remaining standard buttons
        foreach (var item in vm.StandardButtonItems.Skip(1))
        {
            vm.SelectButton(item);
            vm.MarkActiveButtonNotPresent();
        }
        Assert.True(vm.AllStandardButtonsResolved);
        Assert.True(vm.CanProceed);

        await vm.NextStepAsync();
        Assert.Equal(NewRemoteProbeStep.CaptureCustomButtons, vm.CurrentStep);

        // Unsaved freeform draft blocks NextStep until saved or cancelled
        vm.BeginFreeformCapture();
        vm.FreeformButtonLabel = "Star";
        vm.HandleWudfHookEvent(new NewRemoteProbeWudfHookEvent(50, "consumer_report", 3, "02 23 02"));
        Assert.False(vm.CanProceed);
        vm.CommitFreeformButton();
        Assert.True(vm.CanProceed);
        Assert.Single(vm.CustomButtonItems);
        Assert.Equal(NewRemoteProbeButtonStatus.Captured, vm.CustomButtonItems[0].Status);
        Assert.Single(vm.CustomButtonItems[0].Record.WudfHookEvents);

        // Step 5 keeps WudfHook active so voice button hook packets are also captured
        await vm.NextStepAsync();
        Assert.Equal(NewRemoteProbeStep.CaptureVoice, vm.CurrentStep);

        // Run HostInitiatedMicOpen voice test and stop
        await vm.StartVoiceTestAsync(NewRemoteProbeVoiceTestMode.HostInitiatedMicOpen);
        vm.HandleWudfHookEvent(new NewRemoteProbeWudfHookEvent(75, "keyboard_report", 8, "00 00 3E 00 00 00 00 00"));
        backend.VoiceFrameEmitter?.Invoke([0x04, 0x00, 0x02, 0x15]);
        backend.VoiceAudioEmitter?.Invoke("AB5E0003", [0x12, 0x34, 0x56, 0x78, 0x9A]);
        await vm.StopVoiceTestAsync();
        Assert.True(backend.LastStopVoiceMicClose);
        Assert.Equal((byte)0x15, backend.LastStopVoiceSessionId);
        Assert.Equal(NewRemoteProbeVoiceModeResult.Supported, vm.HostInitiatedVoiceAttempt.Result);
        Assert.Single(vm.HostInitiatedVoiceAttempt.WudfHookEvents);

        await vm.NextStepAsync();
        Assert.Equal(NewRemoteProbeStep.ReviewAndExport, vm.CurrentStep);
        Assert.True(backend.StopWudfHookCalls >= 1);
        Assert.Contains("probe_schema=2", vm.RenderedReportText);
        Assert.Contains("[WUDF_HOOK]", vm.RenderedReportText);
        Assert.Contains("WUDF_HOOK +30ms kind=keyboard_report", vm.RenderedReportText);

        vm.CopyLog();
        Assert.Equal(vm.RenderedReportText, copiedText);
        vm.OpenGitHubIssue();
        Assert.NotNull(openedUrl);
        Assert.Contains("github.com/zfdang/remote-buddy-windows/issues/new", openedUrl);
    }

    [Fact]
    public async Task ProbeViewModel_HandlesWudfHookFailure_GatesFreeformKeyIntercept_AndRestartsCaptureOnBackNavigation()
    {
        var backend = new FakeNewRemoteProbeBackend
        {
            NextWudfHookSummary = new NewRemoteProbeWudfHookSummary
            {
                Attempted = true,
                Connected = false,
                Status = "failed",
                Reason = "administrator_required"
            }
        };
        var ble = new NewRemoteProbeBleCandidate("ble-1", 0x112233445566, "Test Remote", true, null, []);
        var hid = new NewRemoteProbeHidCandidate("hid-1", "Test Remote", 0x18D1, 0x9451, 0x0110, 0x112233445566, null, "Bluetooth Low Energy", []);
        backend.BleCandidates.Add(ble);
        backend.HidCandidates.Add(hid);

        using var vm = new NewRemoteProbeViewModel(backend, "v26.12.05.1", "x64");
        await vm.StartSessionAsync();
        await vm.NextStepAsync(); // ProbeBluetooth
        await vm.NextStepAsync(); // CaptureStandardButtons
        Assert.Equal(1, backend.StartHidCaptureCalls);
        Assert.Equal(1, backend.StartWudfHookCalls);
        Assert.True(vm.ShouldInterceptWindowKeys);
        Assert.False(vm.WudfHookSummary.Connected);
        Assert.Equal("administrator_required", vm.WudfHookSummary.Reason);

        foreach (var item in vm.StandardButtonItems)
        {
            vm.SelectButton(item);
            vm.MarkActiveButtonNotPresent();
        }

        await vm.NextStepAsync(); // CaptureCustomButtons
        Assert.False(vm.ShouldInterceptWindowKeys);
        vm.BeginFreeformCapture();
        Assert.True(vm.ShouldInterceptWindowKeys);
        vm.CancelFreeformCapture();
        Assert.False(vm.ShouldInterceptWindowKeys);

        await vm.NextStepAsync(); // CaptureVoice
        await vm.NextStepAsync(); // ReviewAndExport (stops HID and WudfHook capture)
        Assert.True(backend.StopHidCalls >= 1);
        Assert.True(backend.StopWudfHookCalls >= 1);

        int callsBeforeBack = backend.StartHidCaptureCalls;
        int wudfCallsBeforeBack = backend.StartWudfHookCalls;
        await vm.PreviousStepAsync(); // Back to CaptureVoice -> restarts HID & WudfHook capture
        Assert.Equal(callsBeforeBack + 1, backend.StartHidCaptureCalls);
        Assert.Equal(wudfCallsBeforeBack + 1, backend.StartWudfHookCalls);
    }

    [Fact]
    public void NewRemoteProbeWindow_InstantiatesAndLayoutsCleanly()
    {
        Exception? threadEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                var backend = new FakeNewRemoteProbeBackend();
                using var vm = new NewRemoteProbeViewModel(backend, "v26.12.05.1", "x64");
                var resources = new System.Windows.ResourceDictionary
                {
                    ["ThemeBrushConverter"] = new ThemeBrushConverter(),
                    ["BoolToVisibilityConverter"] = new BoolToVisibilityConverter(),
                    ["BoolToBrushConverter"] = new BoolToBrushConverter(),
                    ["BoolToConnectionTextConverter"] = new BoolToConnectionTextConverter(),
                    ["StringToVisibilityConverter"] = new StringToVisibilityConverter(),
                    ["EqualValueToBrushConverter"] = new EqualValueToBrushConverter()
                };
                var window = new NewRemoteProbeWindow(resources) { DataContext = vm };
                window.ApplyTemplate();
                var size = new System.Windows.Size(820, 680);
                window.Measure(size);
                window.Arrange(new System.Windows.Rect(0, 0, size.Width, size.Height));
                window.UpdateLayout();
                window.Close();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (threadEx != null) throw threadEx;
    }

    [Theory]
    [InlineData(@"\\?\HID#{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&012717_PID&32b8_c05d39f86e0c#8&1234&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", true, "Bluetooth Low Energy", 0xC05D39F86E0CUL)]
    [InlineData(@"\\?\HID#{00001124-0000-1000-8000-00805f9b34fb}_VID&000218d1_PID&9450#9&30f9a2b5&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", true, "Bluetooth Classic", 0UL)]
    [InlineData(@"\\?\HID#VID_046D&PID_C52B&MI_00#7&1234&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}", false, "", 0UL)]
    public void HidDeviceReader_DetectsBluetoothHidPathsAndMac(string path, bool expectedIsBt, string expectedTransport, ulong expectedAddress)
    {
        bool actual = HidDeviceReader.IsBluetoothHidPath(path, out string transport);
        Assert.Equal(expectedIsBt, actual);
        Assert.Equal(expectedTransport, transport);
        if (expectedAddress != 0)
        {
            Assert.Equal(expectedAddress, HidDeviceReader.TryExtractBluetoothAddressFromHidPath(path));
        }
    }

    [Theory]
    [InlineData(134, "in_band_header")]
    [InlineData(120, "raw_adpcm_leading_bytes")]
    [InlineData(null, "unclassified_leading_bytes")]
    public void AudioPrefixScope_LabelsFrameFormatAndPreservesSampleCap(int? parsedFrameSize, string expectedKind)
    {
        var hold = new NewRemoteProbeVoiceModeAttempt(NewRemoteProbeVoiceTestMode.HoldMode, tested: true);
        int packetLen = parsedFrameSize ?? 120;
        var frame1 = new byte[packetLen];
        frame1[0] = 0x12; frame1[1] = 0x34; frame1[2] = 0x56; frame1[3] = 0x78; frame1[4] = 0xAA;
        var frame2 = new byte[packetLen];
        frame2[0] = 0x9A; frame2[1] = 0xBC; frame2[2] = 0xDE; frame2[3] = 0xF0;
        var frame3 = new byte[packetLen];
        frame3[0] = 0xFE; frame3[1] = 0xDC; frame3[2] = 0xBA; frame3[3] = 0x98;

        hold.AudioStreamStats.RecordPacket(ATVVProtocol.AudioUuid.ToString(), frame1, 10);
        hold.AudioStreamStats.RecordPacket(ATVVProtocol.AudioUuid.ToString(), frame2, 20);
        hold.AudioStreamStats.RecordPacket(ATVVProtocol.AudioUuid.ToString(), frame3, 30);

        var report = new NewRemoteProbeReport
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            AppVersion = "v26.12.26.1",
            WindowsVersion = "Windows 11",
            Architecture = "x64",
            UserBrandName = "Test",
            UserModelLabel = "Probe",
            BleMetadata = new NewRemoteProbeDeviceMetadata { BleName = "Test Remote" },
            Atvv = new NewRemoteProbeAtvvSummary { ParsedFrameSize = parsedFrameSize },
            HoldVoiceAttempt = hold
        };

        string logText = report.RenderLogText();
        Assert.Equal(2, hold.AudioStreamStats.SampleHeaderPrefixesHex.Count);
        Assert.Contains($"audio_header_prefixes={packetLen}B: 12 34 56 78 | {packetLen}B: 9A BC DE F0", logText);
        Assert.DoesNotContain("FE DC BA 98", logText);
        Assert.Contains($"audio_prefix_scope=first_2_packets_max_4_bytes_each frame_prefix_kind={expectedKind}", logText);

        var zh = AppLocalization.GetTable(AppLocalization.ChineseCode);
        var en = AppLocalization.GetTable(AppLocalization.EnglishCode);
        Assert.Contains("2", zh["Probe_Voice_Privacy"]);
        Assert.Contains("4", zh["Probe_Voice_Privacy"]);
        Assert.Contains("2", zh["About_ProbePrivacy"]);
        Assert.Contains("4", zh["About_ProbePrivacy"]);
        Assert.DoesNotContain("不含音频内容", zh["Onboarding_Step3_ProbeDesc"]);
        Assert.Contains("2", en["Probe_Voice_Privacy"]);
        Assert.Contains("4", en["Probe_Voice_Privacy"]);
        Assert.Contains("2", en["About_ProbePrivacy"]);
        Assert.Contains("4", en["About_ProbePrivacy"]);
        Assert.DoesNotContain("never audio", en["About_ProbePrivacy"], StringComparison.OrdinalIgnoreCase);
    }
}
