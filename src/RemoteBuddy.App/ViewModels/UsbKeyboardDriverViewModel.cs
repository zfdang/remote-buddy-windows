// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.ViewModels;

public partial class UsbKeyboardDriverViewModel : ObservableObject, IDisposable
{
    private readonly Func<bool> _isAdministrator;
    private readonly Action _finishVoiceSession;
    private readonly Func<CancellationToken, IUsbKeyboardSender?> _prepare;
    private readonly Action? _restartAsAdministrator;
    private CancellationTokenSource? _preparationCancellation;
    private Task<IUsbKeyboardSender?>? _preparationTask;
    private IUsbKeyboardSender? _keyboard;
    private bool _disposed;

    internal UsbKeyboardDriverViewModel(Func<bool> isAdministrator, Action finishVoiceSession,
        Func<CancellationToken, IUsbKeyboardSender?>? prepare = null, Action? restartAsAdministrator = null)
    {
        _isAdministrator = isAdministrator;
        _finishVoiceSession = finishVoiceSession;
        _prepare = prepare ?? PrepareKeyboard;
        _restartAsAdministrator = restartAsAdministrator;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsElevation))]
    [NotifyCanExecuteChangedFor(nameof(PrepareCommand))]
    private bool _isRequired;

    private const string DisabledStatus = "虚拟键盘已停用。";

    [ObservableProperty]
    private string _statusMessage = DisabledStatus;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrepareCommand))]
    [NotifyCanExecuteChangedFor(nameof(DisableCommand))]
    private bool _isPreparing;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PrepareCommand))]
    [NotifyCanExecuteChangedFor(nameof(DisableCommand))]
    private bool _isDisabling;

    internal IUsbKeyboardSender? ReadyKeyboard => _keyboard is { IsReady: true } keyboard ? keyboard : null;
    public bool NeedsElevation => IsRequired && !_isAdministrator();
    private bool CanPrepare() => IsRequired && !_disposed && !IsPreparing && !IsDisabling &&
        _isAdministrator() && ReadyKeyboard == null;
    private bool CanDisable() => !_disposed && !IsDisabling && (_keyboard != null ||
        _preparationCancellation is { IsCancellationRequested: false });

    partial void OnIsRequiredChanged(bool value)
    {
        if (!value)
        {
            if (CanDisable()) DisableCommand.Execute(null);
            else if (!IsPreparing && !IsDisabling) StatusMessage = DisabledStatus;
        }
        else if (NeedsElevation) StatusMessage = "本次运行使用普通用户权限。豆包、Chatterfly 的语音快捷键需要先以管理员身份重启。";
    }

    [RelayCommand]
    private void RestartAsAdministrator()
    {
        if (NeedsElevation) _restartAsAdministrator?.Invoke();
    }

    [RelayCommand(CanExecute = nameof(CanPrepare))]
    private async Task PrepareAsync()
    {
        if (!CanPrepare()) return;
        using var cancellation = new CancellationTokenSource();
        _preparationCancellation = cancellation;
        IsPreparing = true;
        StatusMessage = "正在准备虚拟键盘，请等待系统驱动操作完成…";
        var previousKeyboard = _keyboard;
        _keyboard = null;
        _preparationTask = Task.Run(() =>
        {
            DisposeKeyboard(previousKeyboard);
            return cancellation.IsCancellationRequested ? null : _prepare(cancellation.Token);
        });
        try
        {
            var keyboard = await _preparationTask;
            if (_disposed) return;

            // Dispose() owns any task result the dispatcher has not received.
            _preparationTask = null;
            if (cancellation.IsCancellationRequested || keyboard is not { IsReady: true })
            {
                await Task.Run(() => DisposeKeyboard(keyboard));
                if (!_disposed)
                {
                    StatusMessage = cancellation.IsCancellationRequested
                        ? DisabledStatus
                        : "虚拟键盘准备失败，请检查驱动状态后重试。";
                }
                return;
            }

            _keyboard = keyboard;
            StatusMessage = "虚拟键盘已启用，本次运行可使用遥控器触发听写。";
        }
        catch (Exception error)
        {
            AppLogger.Error("USB/IP keyboard preparation failed", error, nameof(UsbKeyboardDriverViewModel));
            if (!_disposed)
            {
                StatusMessage = cancellation.IsCancellationRequested
                    ? DisabledStatus
                    : "虚拟键盘准备失败，请检查驱动状态后重试。";
            }
        }
        finally
        {
            _preparationTask = null;
            _preparationCancellation = null;
            IsPreparing = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanDisable))]
    private async Task DisableAsync()
    {
        if (!CanDisable()) return;
        if (_preparationCancellation is { } cancellation)
        {
            cancellation.Cancel();
            StatusMessage = "已取消启用，正在等待系统驱动操作返回。";
            DisableCommand.NotifyCanExecuteChanged();
            return;
        }

        IsDisabling = true;
        StatusMessage = "正在停用虚拟键盘…";
        try
        {
            _finishVoiceSession();
        }
        finally
        {
            var keyboard = _keyboard;
            _keyboard = null;
            await Task.Run(() => DisposeKeyboard(keyboard));
            if (!_disposed)
            {
                StatusMessage = DisabledStatus;
                IsDisabling = false;
            }
        }
    }

    internal void RefreshReadiness()
    {
        if (_keyboard is { IsReady: false })
            StatusMessage = "虚拟键盘已断开，请重新准备。";
        PrepareCommand.NotifyCanExecuteChanged();
        DisableCommand.NotifyCanExecuteChanged();
    }

    internal void SetKeyboardForTest(IUsbKeyboardSender? keyboard)
    {
        var previousKeyboard = _keyboard;
        _keyboard = keyboard;
        DisposeKeyboard(previousKeyboard);
        RefreshReadiness();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _preparationCancellation?.Cancel();
        if (_preparationTask is { } pending)
        {
            _ = pending.ContinueWith(task =>
            {
                if (task.IsCompletedSuccessfully) DisposeKeyboard(task.Result);
                else _ = task.Exception;
            }, TaskScheduler.Default);
        }

        var keyboard = _keyboard;
        _keyboard = null;
        DisposeKeyboard(keyboard);
    }

    private static IUsbKeyboardSender? PrepareKeyboard(CancellationToken cancellationToken)
    {
        var keyboard = new UsbIpKeyboard();
        if (!cancellationToken.IsCancellationRequested && keyboard.TryPrepare()) return keyboard;

        DisposeKeyboard(keyboard);
        return null;
    }

    private static void DisposeKeyboard(IUsbKeyboardSender? keyboard)
    {
        try { keyboard?.Dispose(); }
        catch (Exception error)
        {
            AppLogger.Error("USB/IP keyboard cleanup failed", error, nameof(UsbKeyboardDriverViewModel));
        }
    }
}
