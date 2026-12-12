// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Bluetooth;
using Xunit;

namespace RemoteBuddy.Tests;

public class GattNotificationSubscribePolicyTests
{
    private enum Status
    {
        Success,
        Unreachable,
        AccessDenied
    }

    private static bool IsSuccess(Status status) => status == Status.Success;

    private static bool IsTransient(Status status) => status == Status.Unreachable;

    [Fact]
    public void RetrySchedule_MatchesBoundedBackoffDefaults()
    {
        Assert.Equal([250, 400], GattNotificationSubscribePolicy.RetryDelaysMilliseconds);
        Assert.Equal(1500, GattNotificationSubscribePolicy.ConnectionReadyWaitMilliseconds);
        Assert.Equal(250, GattNotificationSubscribePolicy.GetNextRetryDelayMilliseconds(0));
        Assert.Equal(400, GattNotificationSubscribePolicy.GetNextRetryDelayMilliseconds(1));
        Assert.Null(GattNotificationSubscribePolicy.GetNextRetryDelayMilliseconds(2));
        Assert.Null(GattNotificationSubscribePolicy.GetNextRetryDelayMilliseconds(-1));
    }

    [Fact]
    public async Task SuccessOnFirstAttempt_DoesNotRetryOrWait()
    {
        int attempts = 0;
        int waits = 0;
        var result = await GattNotificationSubscribePolicy.SubscribeAsync(
            subscribeAsync: _ =>
            {
                attempts++;
                return Task.FromResult(Status.Success);
            },
            isSuccess: IsSuccess,
            isTransientFailure: IsTransient,
            waitForLinkReadyAsync: _ =>
            {
                waits++;
                return Task.FromResult(true);
            },
            retryDelaysMs: [1, 1]);

        Assert.Equal(Status.Success, result.Status);
        Assert.Equal(0, result.RetriesSent);
        Assert.False(result.LinkBecameReady);
        Assert.Equal(1, attempts);
        Assert.Equal(0, waits);
    }

    [Fact]
    public async Task TransientFailure_RetriesInPlaceAndSucceeds()
    {
        int attempts = 0;
        var waitResults = new[] { false, true };
        int waits = 0;
        var retryLog = new List<(int Attempt, Status Status)>();

        var result = await GattNotificationSubscribePolicy.SubscribeAsync(
            subscribeAsync: _ =>
            {
                attempts++;
                return Task.FromResult(attempts < 3 ? Status.Unreachable : Status.Success);
            },
            isSuccess: IsSuccess,
            isTransientFailure: IsTransient,
            waitForLinkReadyAsync: _ => Task.FromResult(waitResults[waits++]),
            retryDelaysMs: [1, 1],
            onRetryAttempt: (attempt, status) => retryLog.Add((attempt, status)));

        Assert.Equal(Status.Success, result.Status);
        Assert.Equal(2, result.RetriesSent);
        Assert.True(result.LinkBecameReady);
        Assert.Equal(3, attempts);
        Assert.Equal(2, waits);
        Assert.Equal([(1, Status.Unreachable), (2, Status.Success)], retryLog);
    }

    [Fact]
    public async Task PersistentTransientFailure_ReturnsLastStatusAfterBoundedRetries()
    {
        int attempts = 0;
        var result = await GattNotificationSubscribePolicy.SubscribeAsync(
            subscribeAsync: _ =>
            {
                attempts++;
                return Task.FromResult(Status.Unreachable);
            },
            isSuccess: IsSuccess,
            isTransientFailure: IsTransient,
            retryDelaysMs: [1, 1, 1, 1]);

        Assert.Equal(Status.Unreachable, result.Status);
        Assert.Equal(4, result.RetriesSent);
        Assert.Equal(5, attempts);
    }

    [Fact]
    public async Task NonTransientFailure_DoesNotRetry()
    {
        int attempts = 0;
        int waits = 0;
        var result = await GattNotificationSubscribePolicy.SubscribeAsync(
            subscribeAsync: _ =>
            {
                attempts++;
                return Task.FromResult(Status.AccessDenied);
            },
            isSuccess: IsSuccess,
            isTransientFailure: IsTransient,
            waitForLinkReadyAsync: _ =>
            {
                waits++;
                return Task.FromResult(true);
            },
            retryDelaysMs: [1, 1]);

        Assert.Equal(Status.AccessDenied, result.Status);
        Assert.Equal(0, result.RetriesSent);
        Assert.Equal(1, attempts);
        Assert.Equal(0, waits);
    }

    [Fact]
    public async Task CallerCancellation_Propagates()
    {
        using var cts = new CancellationTokenSource();
        int attempts = 0;
        var task = GattNotificationSubscribePolicy.SubscribeAsync(
            subscribeAsync: _ =>
            {
                attempts++;
                cts.Cancel();
                return Task.FromResult(Status.Unreachable);
            },
            isSuccess: IsSuccess,
            isTransientFailure: IsTransient,
            retryDelaysMs: [1, 1],
            cancellationToken: cts.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task WaitHelperTimeout_IsToleratedAndRetryStillRuns()
    {
        int attempts = 0;
        var result = await GattNotificationSubscribePolicy.SubscribeAsync(
            subscribeAsync: _ =>
            {
                attempts++;
                return Task.FromResult(attempts < 2 ? Status.Unreachable : Status.Success);
            },
            isSuccess: IsSuccess,
            isTransientFailure: IsTransient,
            waitForLinkReadyAsync: _ => throw new OperationCanceledException(),
            retryDelaysMs: [1, 1]);

        Assert.Equal(Status.Success, result.Status);
        Assert.Equal(1, result.RetriesSent);
        Assert.False(result.LinkBecameReady);
        Assert.Equal(2, attempts);
    }
}
