// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Platform.Windows.Input;
using Xunit;

namespace RemoteBuddy.Tests;

public class UsbKeyboardDriverViewModelTests
{
    [Fact]
    public async Task SelectingSupportedToolLoadsDriverAndFirstVoiceActivatesKeyboard()
    {
        var keyboard = new TestKeyboard();
        var calls = new List<string>();
        using var driver = new UsbKeyboardDriverViewModel(
            () => true, () => calls.Add("end voice"),
            () => { calls.Add("load"); return keyboard; },
            sender => { calls.Add("activate"); return ((TestKeyboard)sender).Activate(); });

        await driver.ActivateForVoiceAsync();
        Assert.Equal("未启用", driver.StatusMessage);
        Assert.Empty(calls);

        driver.IsRequired = true;
        await driver.PendingOperation;
        Assert.Equal("驱动已加载，首次使用时激活", driver.StatusMessage);
        Assert.Equal(["load"], calls);
        Assert.Null(driver.ReadyKeyboard);

        await driver.ActivateForVoiceAsync();
        await driver.ActivateForVoiceAsync();
        Assert.Equal(["load", "activate"], calls);
        Assert.Equal("已激活", driver.StatusMessage);
        Assert.Same(keyboard, driver.ReadyKeyboard);

        driver.IsRequired = false;
        await driver.PendingOperation;
        Assert.Equal(["load", "activate", "end voice"], calls);
        Assert.Equal("未启用", driver.StatusMessage);
        Assert.Null(driver.ReadyKeyboard);
        Assert.True(keyboard.Disposed);
    }

    [Fact]
    public async Task ToolChangeDiscardsActivationThatCompletesLate()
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
            }) { IsRequired = true };

        Task activation = driver.ActivateForVoiceAsync();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Same(activation, driver.ActivateForVoiceAsync());
            Assert.Null(driver.ReadyKeyboard);
            driver.IsRequired = false;
        }
        finally
        {
            canFinishActivation.Set();
        }

        await driver.PendingOperation;
        Assert.Null(driver.ReadyKeyboard);
        Assert.True(keyboard.Disposed);
        Assert.Equal("未启用", driver.StatusMessage);
    }

    [Fact]
    public async Task AFailedLoadCanRetryOnTheFirstVoiceSession()
    {
        int loads = 0;
        var keyboard = new TestKeyboard();
        using var driver = new UsbKeyboardDriverViewModel(
            () => true, () => { }, () => ++loads == 1 ? null : keyboard,
            sender => ((TestKeyboard)sender).Activate()) { IsRequired = true };

        await driver.PendingOperation;
        Assert.Contains("加载失败", driver.StatusMessage);
        await driver.ActivateForVoiceAsync();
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
        }) { IsRequired = true };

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
            sender => ((TestKeyboard)sender).Activate()) { IsRequired = true };

        await driver.ActivateForVoiceAsync();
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
            restartAsAdministrator: () => restarted = true) { IsRequired = true };

        Assert.True(driver.NeedsElevation);
        Assert.Equal("需要管理员权限", driver.StatusMessage);
        await driver.ActivateForVoiceAsync();
        Assert.Null(driver.ReadyKeyboard);

        driver.RestartAsAdministratorCommand.Execute(null);
        Assert.True(restarted);
    }

    [Fact]
    public async Task NeedsAttention_IsFalseWhenAdminAndLoadedOrActive_AndTrueOnErrorOrNeedsAdmin()
    {
        var keyboard = new TestKeyboard();
        using var adminDriver = new UsbKeyboardDriverViewModel(
            () => true, () => { }, () => keyboard, sender => ((TestKeyboard)sender).Activate());
        Assert.False(adminDriver.NeedsAttention);

        adminDriver.IsRequired = true;
        await adminDriver.PendingOperation;
        Assert.False(adminDriver.NeedsAttention);

        await adminDriver.ActivateForVoiceAsync();
        Assert.False(adminDriver.NeedsAttention);

        using var nonAdminDriver = new UsbKeyboardDriverViewModel(() => false, () => { }) { IsRequired = true };
        Assert.True(nonAdminDriver.NeedsAttention);

        using var failedDriver = new UsbKeyboardDriverViewModel(
            () => true, () => { }, () => null) { IsRequired = true };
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
