// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

namespace RemoteBuddy.Core.Bluetooth;

/// <summary>
/// Bounded in-place retry for a GATT client-characteristic-configuration (CCCD) subscribe
/// operation. A freshly acquired <c>BluetoothLEDevice</c> can still report
/// <c>Disconnected</c> while Windows is bringing the link up; a CCCD write issued during
/// that window may fail with a transient <c>Unreachable</c> status. Tearing the whole
/// connection down for that single dropped write is what previously surfaced as a
/// "Failed to subscribe to Audio notifications" error followed by a reconnect cycle.
/// </summary>
/// <remarks>
/// The policy is deliberately transport-agnostic: the caller supplies the subscribe
/// operation, the success/transient predicates, and an optional "wait until the link is
/// ready" callback. This keeps the scheduling logic unit-testable without WinRT types.
/// </remarks>
public static class GattNotificationSubscribePolicy
{
    /// <summary>
    /// Relative delays (milliseconds) before each in-place retry (+250 ms, +650 ms).
    /// </summary>
    public static readonly int[] RetryDelaysMilliseconds = [250, 400];

    /// <summary>
    /// Default upper bound for the "wait until link is Connected" step before a retry.
    /// </summary>
    public const int ConnectionReadyWaitMilliseconds = 1500;

    public static int? GetNextRetryDelayMilliseconds(int retryIndex)
    {
        if (retryIndex < 0 || retryIndex >= RetryDelaysMilliseconds.Length)
        {
            return null;
        }

        return RetryDelaysMilliseconds[retryIndex];
    }

    public readonly record struct SubscribeResult<TStatus>(
        TStatus Status,
        int RetriesSent,
        bool LinkBecameReady);

    /// <summary>
    /// Runs a CCCD subscribe with bounded in-place retries for transient failures.
    /// The initial attempt always runs first; only transient statuses are retried.
    /// </summary>
    public static async Task<SubscribeResult<TStatus>> SubscribeAsync<TStatus>(
        Func<CancellationToken, Task<TStatus>> subscribeAsync,
        Func<TStatus, bool> isSuccess,
        Func<TStatus, bool> isTransientFailure,
        Func<CancellationToken, Task<bool>>? waitForLinkReadyAsync = null,
        int[]? retryDelaysMs = null,
        Action<int, TStatus>? onRetryAttempt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subscribeAsync);
        ArgumentNullException.ThrowIfNull(isSuccess);
        ArgumentNullException.ThrowIfNull(isTransientFailure);

        var delays = retryDelaysMs ?? RetryDelaysMilliseconds;
        cancellationToken.ThrowIfCancellationRequested();

        var status = await subscribeAsync(cancellationToken).ConfigureAwait(false);
        if (isSuccess(status))
        {
            return new SubscribeResult<TStatus>(status, 0, LinkBecameReady: false);
        }

        bool linkBecameReady = false;
        int retriesSent = 0;
        for (int i = 0; i < delays.Length; i++)
        {
            if (!isTransientFailure(status))
            {
                break;
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (waitForLinkReadyAsync is not null)
            {
                try
                {
                    linkBecameReady |= await waitForLinkReadyAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    // Wait helper's own deadline elapsed (not a caller cancellation):
                    // fall through to the retry anyway, the subscribe itself decides.
                }
            }

            try
            {
                await Task.Delay(delays[i], cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                break;
            }

            cancellationToken.ThrowIfCancellationRequested();
            status = await subscribeAsync(cancellationToken).ConfigureAwait(false);
            retriesSent++;
            onRetryAttempt?.Invoke(retriesSent, status);

            if (isSuccess(status))
            {
                break;
            }
        }

        return new SubscribeResult<TStatus>(status, retriesSent, linkBecameReady);
    }
}
