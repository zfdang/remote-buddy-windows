// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Platform.Windows.Input;
using Xunit;

namespace RemoteBuddy.Tests;

public class UsbKeyboardDriverViewModelTests
{
    [Fact]
    public async Task StartupAttachesKeyboardOnceAndRepairsDisconnection()
    {
        var first = new TestKeyboard();
        var next = new TestKeyboard();
        int loads = 0, ended = 0;
        using var driver = new UsbKeyboardDriverViewModel(
            () => true, () => ended++, () => ++loads == 1 ? first : next,
            sender => ((TestKeyboard)sender).Activate());
        await driver.PendingOperation;
        Assert.Same(first, driver.ReadyKeyboard);
        await driver.CheckAsync();
        Assert.Equal(1, loads);
        first.Dispose();
        await driver.CheckAsync();
        Assert.Equal(1, ended);
        Assert.Same(next, driver.ReadyKeyboard);
    }

    [Fact]
    public async Task ActivationRequiresReadySender()
    {
        using var driver = new UsbKeyboardDriverViewModel(() => true, () => { }, () => new TestKeyboard(), _ => true);
        await driver.PendingOperation;
        Assert.True(driver.NeedsAttention);
        Assert.False(driver.IsReady);
    }

    [Fact]
    public async Task ConcurrentChecksShareStartup()
    {
        var keyboard = new TestKeyboard();
        using var canFinishActivation = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var driver = new UsbKeyboardDriverViewModel(
            () => true, () => { }, () => keyboard,
            sender =>
            {
                entered.SetResult();
                Assert.True(canFinishActivation.Wait(TimeSpan.FromSeconds(10)));
                return ((TestKeyboard)sender).Activate();
            });

        Task activation = driver.PendingOperation;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Same(activation, driver.CheckAsync());
            Assert.Null(driver.ReadyKeyboard);
        }
        finally
        {
            canFinishActivation.Set();
        }

        await driver.PendingOperation;
        Assert.Same(keyboard, driver.ReadyKeyboard);
    }

    [Fact]
    public async Task AFailedLoadCanRetryFromPermissions()
    {
        int loads = 0;
        var keyboard = new TestKeyboard();
        using var driver = new UsbKeyboardDriverViewModel(
            () => true, () => { }, () => ++loads == 1 ? null : keyboard,
            sender => ((TestKeyboard)sender).Activate());

        await driver.PendingOperation;
        Assert.Contains("加载失败", driver.StatusMessage);
        driver.RetryCommand.Execute(null);
        await driver.PendingOperation;
        Assert.Equal(2, loads);
        Assert.Same(keyboard, driver.ReadyKeyboard);
    }

    [Fact]
    public async Task DisposeDoesNotWaitForADriverLoadWithoutAnAttachedKeyboard()
    {
        var keyboard = new TestKeyboard();
        using var finishLoad = new ManualResetEventSlim();
        var loading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var driver = new UsbKeyboardDriverViewModel(() => true, () => { }, () =>
        {
            loading.TrySetResult();
            Assert.True(finishLoad.Wait(TimeSpan.FromSeconds(10)));
            return keyboard;
        });

        await loading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            await Task.Run(driver.Dispose).WaitAsync(TimeSpan.FromSeconds(1));
            Assert.False(driver.PendingOperation.IsCompleted);
        }
        finally
        {
            finishLoad.Set();
        }

        await driver.PendingOperation;
        Assert.True(keyboard.Disposed);
    }

    [Fact]
    public async Task DisposeDetachesAnActiveKeyboardBeforeReturning()
    {
        var keyboard = new TestKeyboard();
        using var driver = new UsbKeyboardDriverViewModel(
            () => true, () => { }, () => keyboard,
            sender => ((TestKeyboard)sender).Activate());

        await driver.PendingOperation;
        Assert.Same(keyboard, driver.ReadyKeyboard);

        driver.Dispose();

        Assert.True(keyboard.Disposed);
        Assert.Null(driver.ReadyKeyboard);
    }

    [Fact]
    public async Task StandardPrivilegeDoesNotLoadDriverAndOffersElevation()
    {
        bool restarted = false;
        using var driver = new UsbKeyboardDriverViewModel(
            () => false, () => { }, () => throw new InvalidOperationException("Unexpected driver load."),
            restartAsAdministrator: () => restarted = true);

        Assert.True(driver.NeedsElevation);
        Assert.Equal("需要管理员权限", driver.StatusMessage);
        await driver.PendingOperation;
        Assert.Null(driver.ReadyKeyboard);

        driver.RetryCommand.Execute(null);
        Assert.True(restarted);
    }

    [Fact]
    public async Task NeedsAttention_IsFalseWhenAdminAndLoadedOrActive_AndTrueOnErrorOrNeedsAdmin()
    {
        var keyboard = new TestKeyboard();
        using var adminDriver = new UsbKeyboardDriverViewModel(
            () => true, () => { }, () => keyboard, sender => ((TestKeyboard)sender).Activate());
        Assert.False(adminDriver.NeedsAttention);

        await adminDriver.PendingOperation;
        Assert.False(adminDriver.NeedsAttention);

        await adminDriver.CheckAsync();
        Assert.False(adminDriver.NeedsAttention);

        using var nonAdminDriver = new UsbKeyboardDriverViewModel(() => false, () => { });
        Assert.True(nonAdminDriver.NeedsAttention);

        using var failedDriver = new UsbKeyboardDriverViewModel(
            () => true, () => { }, () => null);
        await failedDriver.PendingOperation;
        Assert.True(failedDriver.NeedsAttention);
    }

    private sealed class TestKeyboard : IUsbKeyboardSender
    {
        public bool Disposed { get; private set; }
        public bool IsReady { get; private set; }
        public bool Activate() => IsReady = true;
        public bool SendDown(string shortcut) => throw new NotSupportedException();
        public bool SendUp(string shortcut) => throw new NotSupportedException();
        public bool Release() => throw new NotSupportedException();
        public bool SendClick(string shortcut) => throw new NotSupportedException();
        public bool SendKey(ushort virtualKey, bool isKeyUp) => throw new NotSupportedException();
        public void Dispose()
        {
            Disposed = true;
            IsReady = false;
        }
    }
}
