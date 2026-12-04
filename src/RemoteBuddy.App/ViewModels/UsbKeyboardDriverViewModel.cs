// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.ViewModels;

public partial class UsbKeyboardDriverViewModel : ObservableObject, IDisposable
{
    private readonly Func<bool> _isAdministrator;
    private readonly Action _finishVoiceSession;
    private readonly Action? _restartAsAdministrator;
    private readonly Func<IUsbKeyboardSender?> _load;
    private readonly Func<IUsbKeyboardSender, bool> _activate;
    private Task _operation = Task.CompletedTask;
    private (int Version, Task Operation)? _activation;
    private IUsbKeyboardSender? _loadedKeyboard;
    private IUsbKeyboardSender? _activeKeyboard;
    private int _version;
    private volatile bool _activatingDevice;
    private bool _disposed;

    internal UsbKeyboardDriverViewModel(Func<bool> isAdministrator, Action finishVoiceSession,
        Func<IUsbKeyboardSender?>? load = null, Func<IUsbKeyboardSender, bool>? activate = null,
        Action? restartAsAdministrator = null)
    {
        _isAdministrator = isAdministrator;
        _finishVoiceSession = finishVoiceSession;
        _load = load ?? LoadKeyboard;
        _activate = activate ?? (keyboard => ((UsbIpKeyboard)keyboard).TryActivate());
        _restartAsAdministrator = restartAsAdministrator;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsElevation))]
    [NotifyPropertyChangedFor(nameof(StatusSummary))]
    private bool _isRequired;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusSummary))]
    private string _statusMessage = "未启用";

    public string StatusSummary => IsRequired ? $"需要 · {StatusMessage}" : "当前无需 · 未启用";

    internal IUsbKeyboardSender? ReadyKeyboard =>
        Volatile.Read(ref _activeKeyboard) is { IsReady: true } keyboard ? keyboard : null;

    public bool NeedsElevation => IsRequired && !_isAdministrator();

    partial void OnIsRequiredChanged(bool value)
    {
        if (_disposed) return;
        int version = Interlocked.Increment(ref _version);
        if (!value)
        {
            _finishVoiceSession();
            Volatile.Write(ref _activeKeyboard, null);
            StatusMessage = "未启用";
            QueueOperation(UnloadKeyboard);
            return;
        }

        if (NeedsElevation)
        {
            StatusMessage = "需要管理员权限";
            return;
        }

        StatusMessage = "正在加载驱动…";
        QueueOperation(() => Load(version));
    }

    [RelayCommand]
    private void RestartAsAdministrator()
    {
        if (NeedsElevation) _restartAsAdministrator?.Invoke();
    }

    internal Task ActivateForVoiceAsync()
    {
        if (_disposed || !IsRequired || NeedsElevation || ReadyKeyboard != null) return Task.CompletedTask;
        int version = Volatile.Read(ref _version);
        if (_activation is { } pending && pending.Version == version && !pending.Operation.IsCompleted)
            return pending.Operation;

        Task operation = QueueOperation(() => Activate(version));
        _activation = (version, operation);
        return operation;
    }

    internal Task PendingOperation => _operation;

    private Task QueueOperation(Action work)
    {
        Task prior = _operation;
        return _operation = Task.Run(async () =>
        {
            await prior.ConfigureAwait(false);
            try { work(); }
            catch (Exception error)
            {
                AppLogger.Error("USB/IP keyboard operation failed", error, nameof(UsbKeyboardDriverViewModel));
            }
        });
    }

    private void Load(int version)
    {
        if (version != Volatile.Read(ref _version) || _loadedKeyboard != null) return;
        try
        {
            _loadedKeyboard = _load();
        }
        catch (Exception error)
        {
            AppLogger.Error("USB/IP keyboard driver load failed", error, nameof(UsbKeyboardDriverViewModel));
        }
        PublishStatus(version, _loadedKeyboard == null ? "驱动加载失败，下次使用时重试" : "驱动已加载，首次使用时激活");
    }

    private void Activate(int version)
    {
        if (version != Volatile.Read(ref _version) || ReadyKeyboard != null) return;
        Load(version);
        if (_loadedKeyboard is not { } keyboard || version != Volatile.Read(ref _version)) return;
        _activatingDevice = true;
        try
        {
            if (version != Volatile.Read(ref _version)) return;
            PublishStatus(version, "正在激活虚拟键盘…");
            bool active = false;
            try { active = _activate(keyboard); }
            catch (Exception error)
            {
                AppLogger.Error("USB/IP keyboard activation failed", error, nameof(UsbKeyboardDriverViewModel));
            }

            if (version != Volatile.Read(ref _version)) return;
            Volatile.Write(ref _activeKeyboard, active ? keyboard : null);
            PublishStatus(version, active ? "已激活" : "激活失败，下次使用时重试");
        }
        finally
        {
            _activatingDevice = false;
        }
    }

    internal void RefreshReadiness()
    {
        if (Volatile.Read(ref _activeKeyboard) is { IsReady: false })
            PublishStatus(Volatile.Read(ref _version), "虚拟键盘已断开，下次使用时重试");
    }

    private void PublishStatus(int version, string status)
    {
        void Apply()
        {
            if (version != Volatile.Read(ref _version)) return;
            StatusMessage = status;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) Apply();
        else dispatcher.BeginInvoke(Apply);
    }

    internal void SetKeyboardForTest(IUsbKeyboardSender? keyboard)
    {
        _loadedKeyboard = keyboard;
        Volatile.Write(ref _activeKeyboard, keyboard);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.Increment(ref _version);
        // A driver load alone does not attach a virtual keyboard to Windows.
        bool deviceMayBeAttached = _activatingDevice || Volatile.Read(ref _activeKeyboard) != null;
        var cleanup = QueueOperation(UnloadKeyboard);
        if (deviceMayBeAttached && !cleanup.Wait(TimeSpan.FromSeconds(2)))
            AppLogger.Warn("Virtual keyboard cleanup did not finish before shutdown.", nameof(UsbKeyboardDriverViewModel));
    }

    private void UnloadKeyboard()
    {
        Volatile.Write(ref _activeKeyboard, null);
        var keyboard = _loadedKeyboard;
        _loadedKeyboard = null;
        keyboard?.Dispose();
    }

    private static IUsbKeyboardSender? LoadKeyboard()
    {
        var keyboard = new UsbIpKeyboard();
        if (keyboard.TryLoad()) return keyboard;
        keyboard.Dispose();
        return null;
    }
}
