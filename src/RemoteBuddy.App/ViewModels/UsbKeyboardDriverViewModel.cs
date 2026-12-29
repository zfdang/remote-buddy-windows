// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.ViewModels;

public partial class UsbKeyboardDriverViewModel : ObservableObject, IDisposable
{
    private enum DriverState
    {
        Disabled,
        NeedsAdmin,
        Loading,
        LoadFailed,
        Activating,
        Active,
        ActivateFailed,
        Disconnected
    }

    private readonly Func<bool> _isAdministrator;
    private readonly Action _finishVoiceSession;
    private readonly Action? _restartAsAdministrator;
    private readonly Func<IUsbKeyboardSender?> _load;
    private readonly Func<IUsbKeyboardSender, bool> _activate;
    private readonly object _queueLock = new();
    private Task _operation = Task.CompletedTask;
    private readonly System.Threading.Timer? _monitor;
    private int _consecutiveFailures;
    internal TimeSpan NextCheckDelay { get; private set; } = Timeout.InfiniteTimeSpan;
    private IUsbKeyboardSender? _loadedKeyboard;
    private IUsbKeyboardSender? _activeKeyboard;
    private int _version;
    private volatile bool _activatingDevice;
    private volatile bool _disposed;
    private DriverState _state = DriverState.Loading;

    internal UsbKeyboardDriverViewModel(Func<bool> isAdministrator, Action finishVoiceSession,
        Func<IUsbKeyboardSender?>? load = null, Func<IUsbKeyboardSender, bool>? activate = null,
        Action? restartAsAdministrator = null)
    {
        _isAdministrator = isAdministrator;
        _finishVoiceSession = finishVoiceSession;
        // Only the desktop host may install a system driver. Headless callers inject a sender.
        _load = load ?? (Application.Current is App ? LoadKeyboard : () => null);
        _activate = activate ?? (keyboard => ((UsbIpKeyboard)keyboard).TryActivate());
        _restartAsAdministrator = restartAsAdministrator;
        if (load == null && Application.Current is App)
        {
            _monitor = new System.Threading.Timer(_ => CheckAsync(automatic: true));
            Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }
        _ = CheckAsync();
    }

    private void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs args)
    {
        if (args.Mode == Microsoft.Win32.PowerModes.Resume) _ = CheckAsync();
    }

    public string StatusMessage => _state switch
    {
        DriverState.NeedsAdmin => AppLocalization.Get("UsbKeyboard_NeedsAdmin"),
        DriverState.Loading => AppLocalization.Get("UsbKeyboard_Loading"),
        DriverState.LoadFailed => AppLocalization.Get("UsbKeyboard_LoadFailed"),
        DriverState.Activating => AppLocalization.Get("UsbKeyboard_Activating"),
        DriverState.Active => AppLocalization.Get("UsbKeyboard_Active"),
        DriverState.ActivateFailed => AppLocalization.Get("UsbKeyboard_ActivateFailed"),
        DriverState.Disconnected => AppLocalization.Get("UsbKeyboard_Disconnected"),
        _ => AppLocalization.Get("UsbKeyboard_Disabled")
    };

    public string StatusSummary => StatusMessage;
    public string StatusDescription => _state switch
    {
        DriverState.Active => AppLocalization.Get("UsbKeyboard_Desc_Active"),
        DriverState.NeedsAdmin => AppLocalization.Get("UsbKeyboard_Desc_NeedsAdmin"),
        _ => StatusMessage
    };

    public string StatusBadgeText => _state switch
    {
        DriverState.Active => AppLocalization.Get("UsbKeyboard_Active"),
        DriverState.Loading or DriverState.Activating => AppLocalization.Get("UsbKeyboard_Badge_Starting"),
        DriverState.NeedsAdmin => AppLocalization.Get("Env_Wudf_Badge_NeedAdmin"),
        DriverState.Disconnected => AppLocalization.Get("UsbKeyboard_Badge_Disconnected"),
        DriverState.LoadFailed or DriverState.ActivateFailed => AppLocalization.Get("UsbKeyboard_Badge_Failed"),
        _ => AppLocalization.Get("UsbKeyboard_Disabled")
    };

    public string StatusBadgeColor => _state switch
    {
        DriverState.Active => "#44FF88",
        DriverState.Loading or DriverState.Activating => "#88CCFF",
        DriverState.NeedsAdmin or DriverState.Disconnected => "#FFB347",
        DriverState.LoadFailed or DriverState.ActivateFailed => "#FF6666",
        _ => "#AAB1BE"
    };

    public string StatusBadgeBgColor => _state switch
    {
        DriverState.Active => "#1C3827",
        DriverState.Loading or DriverState.Activating => "#1E2836",
        DriverState.NeedsAdmin or DriverState.Disconnected => "#3D2E18",
        DriverState.LoadFailed or DriverState.ActivateFailed => "#3D1818",
        _ => "#25272B"
    };

    public string StatusBadgeBorderColor => _state switch
    {
        DriverState.Active => "#2D6A42",
        DriverState.Loading or DriverState.Activating => "#385373",
        DriverState.NeedsAdmin or DriverState.Disconnected => "#8A5A1A",
        DriverState.LoadFailed or DriverState.ActivateFailed => "#8A2D2D",
        _ => "#3E4249"
    };

    public bool IsReady => ReadyKeyboard != null;

    internal IUsbKeyboardSender? ReadyKeyboard =>
        Volatile.Read(ref _activeKeyboard) is { IsReady: true } keyboard ? keyboard : null;

    internal bool CanSendOrStarting => IsReady || _state is DriverState.Loading or DriverState.Activating;
    public bool NeedsElevation => !_isAdministrator();
    public string RetryLabel => AppLocalization.Get(NeedsElevation ? "Warning_Action_RestartAdmin" : "UsbKeyboard_Retry");
    public bool NeedsAttention => _state is
        DriverState.NeedsAdmin or
        DriverState.LoadFailed or
        DriverState.ActivateFailed or
        DriverState.Disconnected;

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(RetryLabel));
        OnPropertyChanged(nameof(StatusMessage));
        OnPropertyChanged(nameof(StatusSummary));
        OnPropertyChanged(nameof(StatusDescription));
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(StatusBadgeColor));
        OnPropertyChanged(nameof(StatusBadgeBgColor));
        OnPropertyChanged(nameof(StatusBadgeBorderColor));
    }

    [RelayCommand]
    private void Retry()
    {
        if (NeedsElevation) _restartAsAdministrator?.Invoke();
        else _ = CheckAsync();
    }

    internal Task CheckAsync(bool automatic = false)
    {
        bool needsAdmin = NeedsElevation;
        int version;
        lock (_queueLock)
        {
            if (_disposed || !_operation.IsCompleted) return _operation;
            version = _version;
            if (!needsAdmin)
            {
                if (!automatic) _consecutiveFailures = 0;
                return QueueOperationLocked(() =>
                {
                    try { CheckDevice(version); }
                    finally { ScheduleNextCheck(version); }
                });
            }
        }

        if (_state != DriverState.NeedsAdmin)
        {
            AppLogger.Info("USB/IP virtual keyboard requires administrator privileges", nameof(UsbKeyboardDriverViewModel));
            PublishStatus(version, DriverState.NeedsAdmin);
        }
        return Task.CompletedTask;
    }

    // Rearm only after this attempt finishes, including failed loads and HID timeouts.
    private void ScheduleNextCheck(int version)
    {
        bool ready = ReadyKeyboard != null;
        int failures;
        int delaySeconds;
        lock (_queueLock)
        {
            if (_disposed || version != _version) return;
            _consecutiveFailures = ready ? 0 : Math.Min(4, _consecutiveFailures + 1);
            failures = _consecutiveFailures;
            NextCheckDelay = TimeSpan.FromSeconds(15 << Math.Max(0, _consecutiveFailures - 1));
            delaySeconds = (int)NextCheckDelay.TotalSeconds;
            _monitor?.Change(NextCheckDelay, Timeout.InfiniteTimeSpan);
        }

        if (!ready)
            AppLogger.Warn($"USB/IP virtual keyboard retry scheduled in {delaySeconds}s (failures={failures})", nameof(UsbKeyboardDriverViewModel));
    }

    private void CheckDevice(int version)
    {
        if (version != Volatile.Read(ref _version)) return;
        if (_activeKeyboard is { } current)
        {
            if (current.IsReady && (current is not UsbIpKeyboard usb || usb.IsDevicePresent())) return;
            AppLogger.Warn("USB/IP virtual keyboard disconnected; reconnecting", nameof(UsbKeyboardDriverViewModel));
            UnloadKeyboard();
            PublishStatus(version, DriverState.Disconnected);
        }
        else
        {
            PublishStatus(version, DriverState.Loading);
        }
        Activate(version);
    }

    internal Task PendingOperation
    {
        get { lock (_queueLock) return _operation; }
    }

    private Task QueueOperationLocked(Action work)
    {
        Task prior = _operation;
        return _operation = Task.Run(async () =>
        {
            await prior.ConfigureAwait(false);
            try { work(); }
            catch (Exception error)
            {
                if (!_disposed) PublishStatus(Volatile.Read(ref _version), DriverState.ActivateFailed);
                AppLogger.Error("USB/IP keyboard operation failed", error, nameof(UsbKeyboardDriverViewModel));
            }
        });
    }

    private void Load(int version)
    {
        if (version != Volatile.Read(ref _version) || _loadedKeyboard != null) return;
        bool threw = false;
        try
        {
            _loadedKeyboard = _load();
        }
        catch (Exception error)
        {
            threw = true;
            AppLogger.Error("USB/IP keyboard driver load failed", error, nameof(UsbKeyboardDriverViewModel));
        }
        if (_loadedKeyboard == null)
        {
            if (!threw)
                AppLogger.Warn("USB/IP virtual keyboard driver failed to load", nameof(UsbKeyboardDriverViewModel));
            PublishStatus(version, DriverState.LoadFailed);
        }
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
            PublishStatus(version, DriverState.Activating);
            bool active = false;
            bool threw = false;
            try { active = _activate(keyboard) && keyboard.IsReady; }
            catch (Exception error)
            {
                threw = true;
                AppLogger.Error("USB/IP keyboard activation failed", error, nameof(UsbKeyboardDriverViewModel));
            }

            if (version != Volatile.Read(ref _version)) return;
            Volatile.Write(ref _activeKeyboard, active ? keyboard : null);
            if (active)
                AppLogger.Info("USB/IP virtual keyboard active", nameof(UsbKeyboardDriverViewModel));
            else if (!threw)
                AppLogger.Warn("USB/IP virtual keyboard activation did not reach ready state", nameof(UsbKeyboardDriverViewModel));
            PublishStatus(version, active ? DriverState.Active : DriverState.ActivateFailed);
        }
        finally
        {
            _activatingDevice = false;
        }
    }

    internal void RefreshReadiness()
    {
        if (Volatile.Read(ref _activeKeyboard) is { IsReady: false })
            _ = CheckAsync();
    }

    private void SetState(DriverState state)
    {
        _state = state;
        if (state == DriverState.Disconnected) _finishVoiceSession();
        OnPropertyChanged(nameof(IsReady));
        OnPropertyChanged(nameof(NeedsAttention));
        OnPropertyChanged(nameof(StatusMessage));
        OnPropertyChanged(nameof(StatusSummary));
        OnPropertyChanged(nameof(StatusDescription));
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(StatusBadgeColor));
        OnPropertyChanged(nameof(StatusBadgeBgColor));
        OnPropertyChanged(nameof(StatusBadgeBorderColor));
    }

    private void PublishStatus(int version, DriverState state)
    {
        void Apply()
        {
            if (version != Volatile.Read(ref _version)) return;
            SetState(state);
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) Apply();
        else dispatcher.BeginInvoke(Apply);
    }

    internal void SetKeyboardForTest(IUsbKeyboardSender? keyboard)
    {
        lock (_queueLock)
        {
            Interlocked.Increment(ref _version);
            _loadedKeyboard = keyboard;
            Volatile.Write(ref _activeKeyboard, keyboard);
        }
        if (keyboard != null) SetState(DriverState.Active);
    }

    public void Dispose()
    {
        Task cleanup;
        bool deviceMayBeAttached;
        lock (_queueLock)
        {
            if (_disposed) return;
            _disposed = true;
            _monitor?.Dispose();
            if (_monitor != null) Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            Interlocked.Increment(ref _version);
            // A driver load alone does not attach a virtual keyboard to Windows.
            deviceMayBeAttached = _activatingDevice || Volatile.Read(ref _activeKeyboard) != null;
            cleanup = QueueOperationLocked(UnloadKeyboard);
        }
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
