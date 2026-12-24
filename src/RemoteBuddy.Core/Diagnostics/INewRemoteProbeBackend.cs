// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Protocols;

namespace RemoteBuddy.Core.Diagnostics;

public sealed record NewRemoteProbeBleResult(
    bool Success,
    string? ErrorMessage,
    NewRemoteProbeDeviceMetadata Metadata,
    IReadOnlyList<NewRemoteProbeGattService> GattServices,
    NewRemoteProbeAtvvSummary AtvvSummary,
    ATVVCapabilities? ParsedAtvvCapabilities,
    ushort? AtvvAudioAttributeHandle,
    string? ReportDescriptorHex);

public interface INewRemoteProbeBackend : IDisposable
{
    bool IsAdministrator { get; }

    Task<bool> IsBluetoothAvailableAsync(CancellationToken ct = default);
    Task<IReadOnlyList<NewRemoteProbeBleCandidate>> DiscoverBleCandidatesAsync(CancellationToken ct = default);
    IReadOnlyList<NewRemoteProbeHidCandidate> DiscoverHidCandidates();

    Task<NewRemoteProbeBleResult> ProbeBluetoothAsync(
        NewRemoteProbeBleCandidate candidate,
        Action<string> log,
        CancellationToken ct = default);

    Task<(bool Started, string? ErrorMessage)> StartHidCaptureAsync(
        NewRemoteProbeHidCandidate candidate,
        nint windowHandle,
        Action<NewRemoteProbeHidEventSample> onHidEvent,
        Action<string> log);

    void ProcessRawInput(nint lParam);
    void StopHidCapture(nint windowHandle);

    Task<NewRemoteProbeWudfHookSummary> StartWudfHookCaptureAsync(
        NewRemoteProbeBleCandidate? bleCandidate,
        NewRemoteProbeHidCandidate? hidCandidate,
        Action<NewRemoteProbeWudfHookEvent> onHookEvent,
        Action<NewRemoteProbeWudfHookSummary> onSummaryUpdated,
        Action<string> log);

    void StopWudfHookCapture();

    bool RestartAsAdministrator();
    void OpenBluetoothSettings();

    Task StartVoiceCaptureAsync(
        NewRemoteProbeVoiceTestMode mode,
        Action<NewRemoteProbeVoicePacketEvent> onControlPacket,
        Action<string, byte[]> onAudioPacket,
        Action<string> onHostMicOpenSent,
        Action<byte[]> onObservedControlFrame,
        Action<string> log,
        CancellationToken ct = default);

    Task StopVoiceCaptureAsync(
        bool shouldSendMicClose,
        byte sessionId,
        Action<NewRemoteProbeVoicePacketEvent> onControlPacket,
        Action<string> log);

    void StopAll();
}
