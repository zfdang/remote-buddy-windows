using RemoteBuddy.Core.Audio;
using RemoteBuddy.Platform.Windows.Bluetooth;
using Xunit;

namespace RemoteBuddy.Tests;

public sealed class VoiceAudioInactivityTimeoutTests
{
    [Fact]
    public void DefaultNoAudioPacketTimeout_IsTwoSeconds()
    {
        using var manager = new WinRtBluetoothManager();
        Assert.Equal(2000, manager.NoAudioPacketTimeoutMsForTest);
    }

    [Fact]
    public async Task RemoteInitiatedSession_WithNoAudioPackets_TriggersInactivityTimeoutAndStops()
    {
        long nowMs = 10_000;
        var timedOut = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var manager = new WinRtBluetoothManager
        {
            TickCountProviderForTest = () => nowMs,
            SessionWatchdogIntervalMsForTest = 15,
            StartAudioHandlerForTest = () => true,
            SendClosePacketHandlerForTest = _ => Task.CompletedTask
        };
        manager.VoiceAudioInactivityTimedOut += addr => timedOut.TrySetResult(addr);
        manager.VoiceSessionEnded += addr => ended.TrySetResult(addr);

        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, ATVVProtocol.InteractionHoldToTalk, 0x02, 0x01]);
        Assert.True(manager.IsStreaming);

        // At 1999ms, the 2000ms threshold has not been reached.
        nowMs = 11_999;
        await Task.Delay(60);
        Assert.False(timedOut.Task.IsCompleted);
        Assert.True(manager.IsStreaming);

        // At 2000ms, the watchdog fires VoiceAudioInactivityTimedOut and stops the session.
        nowMs = 12_000;
        await timedOut.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(manager.IsStreaming);
    }

    [Fact]
    public async Task RemoteInitiatedSession_ReceivingAudioPackets_ResetsInactivityWindow()
    {
        long nowMs = 20_000;
        var timedOut = new TaskCompletionSource<ulong>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var manager = new WinRtBluetoothManager
        {
            TickCountProviderForTest = () => nowMs,
            SessionWatchdogIntervalMsForTest = 15,
            StartAudioHandlerForTest = () => true,
            SendClosePacketHandlerForTest = _ => Task.CompletedTask
        };
        manager.VoiceAudioInactivityTimedOut += addr => timedOut.TrySetResult(addr);

        manager.HandleControlPacketForTest([ATVVProtocol.OpcodeAudioStart, ATVVProtocol.InteractionHoldToTalk, 0x02, 0x02]);
        Assert.True(manager.IsStreaming);

        // Receive an audio packet at 1.5s, resetting the 2s inactivity window.
        nowMs = 21_500;
        manager.RecordAudioPacketForTest();

        // At 3.0s total elapsed (1.5s since last packet), session must stay alive.
        nowMs = 23_000;
        await Task.Delay(60);
        Assert.False(timedOut.Task.IsCompleted);
        Assert.True(manager.IsStreaming);

        // At 3.5s total elapsed (2.0s since last packet), watchdog fires.
        nowMs = 23_500;
        await timedOut.Task.WaitAsync(TimeSpan.FromSeconds(2));
    }
}
