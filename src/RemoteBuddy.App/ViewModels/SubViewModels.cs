// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.InputTools;
using RemoteBuddy.Core.Integrations;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Platform.Windows.Audio;
using RemoteBuddy.Platform.Windows.Bluetooth;
using RemoteBuddy.Platform.Windows.Input;
using RemoteBuddy.Platform.Windows.Services;

namespace RemoteBuddy.App.ViewModels;

internal static class ActionFeedbackSyncHelper
{
    internal static bool ApplyMode(
        ActionFeedbackDisplayMode mode,
        ref bool hideAll,
        ref bool hideSuccess,
        ConfigService config,
        Action<string> notify,
        Action? preferencesChanged)
    {
        if (!Enum.IsDefined(mode)) return false;
        var current = ActionFeedbackDisplayModeHelper.FromFlags(hideAll, hideSuccess);
        if (mode == current) return false;

        var (nextHideAll, nextHideSuccess) = ActionFeedbackDisplayModeHelper.ToFlags(mode, hideSuccess);
        bool changed = false;
        if (hideAll != nextHideAll)
        {
            hideAll = nextHideAll;
            notify(nameof(SettingsViewModel.HideAllActionFeedback));
            notify(nameof(SettingsViewModel.IsSuccessActionFeedbackToggleEnabled));
            changed = true;
        }
        if (hideSuccess != nextHideSuccess)
        {
            hideSuccess = nextHideSuccess;
            notify(nameof(SettingsViewModel.HideSuccessActionFeedback));
            changed = true;
        }

        if (changed)
        {
            notify(nameof(SettingsViewModel.ActionFeedbackMode));
            bool updatedHideAll = hideAll;
            bool updatedHideSuccess = hideSuccess;
            config.Update(cfg =>
            {
                cfg.HideAllActionFeedback = updatedHideAll;
                cfg.HideSuccessActionFeedback = updatedHideSuccess;
            });
            preferencesChanged?.Invoke();
        }

        return changed;
    }

    internal static void SyncFromConfig(
        ref bool hideAll,
        ref bool hideSuccess,
        ConfigService config,
        Action<string> notify)
    {
        bool changed = false;
        if (hideAll != config.Current.HideAllActionFeedback)
        {
            hideAll = config.Current.HideAllActionFeedback;
            notify(nameof(SettingsViewModel.HideAllActionFeedback));
            notify(nameof(SettingsViewModel.IsSuccessActionFeedbackToggleEnabled));
            changed = true;
        }
        if (hideSuccess != config.Current.HideSuccessActionFeedback)
        {
            hideSuccess = config.Current.HideSuccessActionFeedback;
            notify(nameof(SettingsViewModel.HideSuccessActionFeedback));
            changed = true;
        }
        if (changed)
        {
            notify(nameof(SettingsViewModel.ActionFeedbackMode));
        }
    }
}

public partial class DevicesViewModel : ObservableObject, IDisposable
{
    private readonly ConfigService _config;
    private readonly IBluetoothManager _bt;
    private readonly Action<WizardMode>? _openWizard;
    private readonly Action? _openNewRemoteProbe;
    private readonly Action<RemoteDevice> _onDeviceDiscovered;
    private readonly Action<ulong, bool, string> _onConnectionChanged;
    private readonly Action<ulong, RemoteConnectionDisplayState> _onConnectionDisplayStateChanged;
    private readonly object _gainSaveLock = new();
    private System.Threading.Timer? _gainSaveTimer;
    private bool _hasPendingGainSave;
    private bool _isReloading;
    private volatile bool _disposed;
    private readonly HashSet<ulong> _pendingHidLookups = [];
    private readonly Dictionary<ulong, (HidDeviceInfo? Info, DateTimeOffset CheckedAt)> _hidLookupCache = [];
    private readonly SemaphoreSlim _hidLookupGate = new(1, 1);
    private const int GainSaveDebounceMs = 300;

    [ObservableProperty]
    private ObservableCollection<RemoteDevice> _discoveredDevices = new();

    [ObservableProperty]
    private RemoteDevice? _selectedDevice;

    [ObservableProperty]
    private float _deviceGain = RemoteDevice.DefaultMicrophoneGain;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConnectionFeedback))]
    private string _connectionFeedbackMessage = string.Empty;

    public bool HasConnectionFeedback => !string.IsNullOrEmpty(ConnectionFeedbackMessage);

    public event Action? DevicesChanged;

    public bool HasDevices => DiscoveredDevices.Count > 0;
    public bool CanOpenNewRemoteProbe => _openNewRemoteProbe != null;

    public DevicesViewModel(
        ConfigService config,
        IBluetoothManager bt,
        Action<WizardMode>? openWizard = null,
        Action? openNewRemoteProbe = null)
    {
        _config = config;
        _bt = bt;
        _openWizard = openWizard;
        _openNewRemoteProbe = openNewRemoteProbe;

        foreach (var dev in _config.Current.Devices)
        {
            dev.PropertyChanged += OnDevicePropertyChanged;
            dev.IsConnected = _bt.IsDeviceReady(dev.BluetoothAddress);
            dev.ConnectionDisplayState = _bt.GetDeviceConnectionState(dev.BluetoothAddress);
        }

        foreach (var dev in RemoteDeviceNamePolicy.PrioritizeConnected(_config.Current.Devices, d => d.IsConnected))
        {
            DiscoveredDevices.Add(dev);
        }

        _selectedDevice = DiscoveredDevices.FirstOrDefault(d => d.Id == _config.Current.SelectedDeviceId);
        if (_selectedDevice != null)
        {
            _bt.SetDeviceVoiceSettings(_selectedDevice);
        }

        _onDeviceDiscovered = (dev) =>
        {
            void Update()
            {
                var existing = DiscoveredDevices.FirstOrDefault(d =>
                    (dev.BluetoothAddress != 0 && d.BluetoothAddress == dev.BluetoothAddress) ||
                    (!string.IsNullOrEmpty(dev.Id) && d.Id == dev.Id));
                if (existing != null)
                {
                    existing.Name = dev.Name;
                    existing.ModelType = dev.ModelType;
                }
            }

            if (App.Current?.Dispatcher != null && !App.Current.Dispatcher.CheckAccess())
            {
                App.Current.Dispatcher.BeginInvoke(Update);
            }
            else
            {
                Update();
            }
        };
        _bt.DeviceDiscovered += _onDeviceDiscovered;

        _onConnectionChanged = (addr, connected, name) =>
        {
            void Update()
            {
                foreach (var dev in DiscoveredDevices)
                {
                    dev.IsConnected = _bt.IsDeviceReady(dev.BluetoothAddress);
                    dev.ConnectionDisplayState = _bt.GetDeviceConnectionState(dev.BluetoothAddress);
                }
                SortDiscoveredDevicesInPlace();
                var connectedDev = DiscoveredDevices.FirstOrDefault(d => d.IsConnected);
                if (connectedDev != null)
                {
                    ConnectionFeedbackMessage = string.Empty;
                }
                if (connectedDev != null && (SelectedDevice == null || !DiscoveredDevices.Contains(SelectedDevice)))
                {
                    SelectedDevice = connectedDev;
                }
                RefreshHardwareDetails();
            }

            if (App.Current?.Dispatcher != null && !App.Current.Dispatcher.CheckAccess())
            {
                App.Current.Dispatcher.BeginInvoke(Update);
            }
            else
            {
                Update();
            }
        };
        _onConnectionDisplayStateChanged = (addr, state) =>
        {
            void Update()
            {
                var dev = DiscoveredDevices.FirstOrDefault(d => d.BluetoothAddress == addr);
                if (dev != null)
                {
                    dev.ConnectionDisplayState = state;
                }
                if (state == RemoteConnectionDisplayState.Connected)
                {
                    ConnectionFeedbackMessage = string.Empty;
                }
            }

            if (App.Current?.Dispatcher != null && !App.Current.Dispatcher.CheckAccess())
            {
                App.Current.Dispatcher.BeginInvoke(Update);
            }
            else
            {
                Update();
            }
        };
        _bt.ConnectionStatusChanged += _onConnectionChanged;
        _bt.ConnectionDisplayStateChanged += _onConnectionDisplayStateChanged;
        _bt.ConnectedDeviceInformationChanged += OnConnectedDeviceInformationChanged;
        _bt.BatteryLevelChanged += OnBatteryLevelChanged;
        RefreshHardwareDetails();
    }

    public DevicesViewModel(ConfigService config, IBluetoothManager bt, Action openOnboarding)
        : this(config, bt, mode => openOnboarding())
    {
    }

    public void Reload()
    {
        bool anyModelRefined = false;
        _isReloading = true;
        try
        {
            foreach (var dev in DiscoveredDevices)
            {
                dev.PropertyChanged -= OnDevicePropertyChanged;
            }
            DiscoveredDevices.Clear();
            foreach (var dev in _config.Current.Devices)
            {
                dev.PropertyChanged += OnDevicePropertyChanged;
                dev.IsConnected = _bt.IsDeviceReady(dev.BluetoothAddress);
                dev.ConnectionDisplayState = _bt.GetDeviceConnectionState(dev.BluetoothAddress);
            }

            foreach (var dev in RemoteDeviceNamePolicy.PrioritizeConnected(_config.Current.Devices, d => d.IsConnected))
            {
                DiscoveredDevices.Add(dev);
            }
            SelectedDevice = DiscoveredDevices.FirstOrDefault(d => d.Id == _config.Current.SelectedDeviceId);
            if (SelectedDevice != null)
            {
                _bt.SetDeviceVoiceSettings(SelectedDevice);
            }
            OnPropertyChanged(nameof(HasDevices));
            anyModelRefined = RefreshHardwareDetailsCore();
        }
        finally
        {
            _isReloading = false;
        }

        if (anyModelRefined)
        {
            _config.Save();
            DevicesChanged?.Invoke();
        }
    }

    private void OnConnectedDeviceInformationChanged(ulong address)
    {
        if (App.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(RefreshHardwareDetails);
        }
        else
        {
            RefreshHardwareDetails();
        }
    }

    private void OnBatteryLevelChanged(ulong address)
    {
        if (App.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(RefreshHardwareDetails);
        }
        else
        {
            RefreshHardwareDetails();
        }
    }

    private void RefreshHardwareDetails()
    {
        if (RefreshHardwareDetailsCore() && !_isReloading)
        {
            _config.Save();
            DevicesChanged?.Invoke();
        }
    }

    private bool RefreshHardwareDetailsCore()
    {
        bool anyModelRefined = false;
        foreach (var device in DiscoveredDevices)
        {
            ulong address = device.BluetoothAddress;
            device.BatteryLevel = _bt.GetBatteryLevel(address);
            var bluetooth = _bt.GetDeviceInformation(address);
            bool hasBluetoothIdentity = bluetooth is { PnpId: not null, ProductVersion: not null };
            HidDeviceInfo? hid = null;
            if (address != 0 && _hidLookupCache.TryGetValue(address, out var cached))
                hid = cached.Info;

            device.HardwareInformation = address == 0 || hasBluetoothIdentity
                ? bluetooth
                : AddHidIdentity(address, bluetooth, hid);

            if (address != 0 && (string.IsNullOrEmpty(device.HidDevicePath) || !hasBluetoothIdentity))
            {
                // Device enumeration can block in Windows. Coalesce repeated connection and
                // battery notifications and keep the lookup off the dispatcher.
                var lifetime = hid == null ? TimeSpan.FromSeconds(10) : TimeSpan.FromSeconds(30);
                if (!_hidLookupCache.TryGetValue(address, out cached) || DateTimeOffset.UtcNow - cached.CheckedAt >= lifetime)
                    ScheduleHidLookup(address, device.HidDevicePath);
            }

            if (device.ApplyHardwareModelRefinement(device.HardwareInformation))
            {
                anyModelRefined = true;
            }
        }

        return anyModelRefined;
    }

    private void ScheduleHidLookup(ulong address, string? path)
    {
        var dispatcher = App.Current?.Dispatcher;
        if (_disposed || dispatcher == null || dispatcher.HasShutdownStarted || !_pendingHidLookups.Add(address)) return;
        _ = ResolveHidDetailsAsync(address, path, dispatcher);
    }

    private async Task ResolveHidDetailsAsync(ulong address, string? path, System.Windows.Threading.Dispatcher dispatcher)
    {
        try
        {
            HidDeviceInfo? hid;
            await _hidLookupGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed) return;
                hid = await Task.Run(() =>
                {
                    var elapsed = Stopwatch.StartNew();
                    string addressHex = address.ToString("X12");
                    var info = path != null && path.Contains(addressHex, StringComparison.OrdinalIgnoreCase)
                        ? HidDeviceReader.QueryDeviceInfo(path)
                        : null;
                    info ??= HidDeviceReader.FindBestDevice(address);
                    if (!_disposed && elapsed.ElapsedMilliseconds >= 100)
                        AppLogger.Info($"HID details lookup: addr=0x{address:X12}, elapsedMs={elapsed.ElapsedMilliseconds}", "DevicesViewModel");
                    return info;
                }).ConfigureAwait(false);
            }
            finally
            {
                _hidLookupGate.Release();
            }

            if (dispatcher.HasShutdownStarted) return;
            await dispatcher.InvokeAsync(() =>
            {
                _pendingHidLookups.Remove(address);
                if (_disposed) return;
                _hidLookupCache[address] = (hid, DateTimeOffset.UtcNow);
                var device = DiscoveredDevices.FirstOrDefault(d => d.BluetoothAddress == address);
                if (device == null) return;

                if (hid != null && string.IsNullOrEmpty(device.HidDevicePath))
                {
                    device.HidDevicePath = hid.Path;
                    device.HidUsagePage = hid.UsagePage;
                    device.HidUsage = hid.Usage;
                    device.HidReportLength = hid.InputReportByteLength;
                    device.HidCaptureStatus = AppLocalization.Get("Devices_HidStatus_Ready");
                }
                var bluetooth = _bt.GetDeviceInformation(address);
                device.HardwareInformation = bluetooth is { PnpId: not null, ProductVersion: not null }
                    ? bluetooth : AddHidIdentity(address, bluetooth, hid);
                if (device.ApplyHardwareModelRefinement(device.HardwareInformation))
                {
                    _config.Save();
                    DevicesChanged?.Invoke();
                }
            });
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"HID details lookup failed for 0x{address:X12}: {ex.Message}", "DevicesViewModel");
            if (!dispatcher.HasShutdownStarted)
                await dispatcher.InvokeAsync(() => _pendingHidLookups.Remove(address));
        }
    }

    internal static RemoteDeviceInformation? AddHidIdentity(
        ulong address, RemoteDeviceInformation? bluetooth, HidDeviceInfo? hid)
    {
        if (hid is not { VendorId: ushort vendor, ProductId: ushort product } || vendor == 0)
            return bluetooth;

        var information = bluetooth ?? new RemoteDeviceInformation(address);
        bool useHidVersion = information.PnpId is null || information.PnpId == (vendor, product);
        return information with
        {
            PnpId = information.PnpId ?? (vendor, product),
            ProductVersion = information.ProductVersion ?? (useHidVersion ? hid.VersionNumber : null)
        };
    }

    private void OnDevicePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isReloading) return;
        if (sender is RemoteDevice dev)
        {
            if (e.PropertyName == nameof(RemoteDevice.Gain))
            {
                _bt.SetDeviceVoiceSettings(dev);
                ScheduleGainSave();
            }
            else if (e.PropertyName == nameof(RemoteDevice.VoiceButtonMode))
            {
                _bt.SetDeviceVoiceSettings(dev);
                _config.Save();
            }
        }
    }

    private void ScheduleGainSave()
    {
        lock (_gainSaveLock)
        {
            if (_disposed) return;
            _hasPendingGainSave = true;
            _gainSaveTimer ??= new System.Threading.Timer(_ => FlushPendingGainSave(), null, GainSaveDebounceMs, Timeout.Infinite);
            _gainSaveTimer.Change(GainSaveDebounceMs, Timeout.Infinite);
        }
    }

    public void FlushPendingGainSave()
    {
        bool shouldSave;
        lock (_gainSaveLock)
        {
            shouldSave = _hasPendingGainSave;
            _hasPendingGainSave = false;
            _gainSaveTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        }
        if (shouldSave)
        {
            _config.Save();
        }
    }

    public void Dispose()
    {
        FlushPendingGainSave();
        lock (_gainSaveLock)
        {
            _disposed = true;
            _gainSaveTimer?.Dispose();
            _gainSaveTimer = null;
        }
        _bt.DeviceDiscovered -= _onDeviceDiscovered;
        _bt.ConnectionStatusChanged -= _onConnectionChanged;
        _bt.ConnectionDisplayStateChanged -= _onConnectionDisplayStateChanged;
        _bt.ConnectedDeviceInformationChanged -= OnConnectedDeviceInformationChanged;
        _bt.BatteryLevelChanged -= OnBatteryLevelChanged;
        foreach (var dev in DiscoveredDevices)
        {
            dev.PropertyChanged -= OnDevicePropertyChanged;
        }
    }

    internal Action<string> OpenUrlAction { get; set; } = AppLinks.OpenExternalUrl;

    public string DevicesFaqUrl => AppLinks.DevicesFaqUrl;

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(DevicesFaqUrl));
        foreach (var dev in DiscoveredDevices)
            dev.RefreshLocalization();
    }

    [RelayCommand]
    public void AddDevice()
    {
        _openWizard?.Invoke(WizardMode.DeviceOnly);
    }

    [RelayCommand]
    public void OpenNewRemoteProbe()
    {
        _openNewRemoteProbe?.Invoke();
    }

    [RelayCommand]
    public void OpenDeviceGuide() => OpenUrlAction(AppLinks.DevicesFaqUrl);

    [RelayCommand]
    public void OpenBluetoothSettings() => OpenUrlAction("ms-settings:bluetooth");

    [RelayCommand]
    public void DismissConnectionFeedback() => ConnectionFeedbackMessage = string.Empty;

    [RelayCommand]
    public async Task ConnectDeviceAsync(RemoteDevice? device)
    {
        if (device == null) return;

        ConnectionFeedbackMessage = string.Empty;
        bool ok = false;
        string? errorMessage = null;
        try
        {
            _bt.SetDeviceVoiceSettings(device);
            ok = await _bt.ConnectAsync(device.BluetoothAddress);
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            AppLogger.Error($"ConnectDeviceAsync failed for '{device.Name}' (0x{device.BluetoothAddress:X12})", ex, "DevicesViewModel");
        }

        if (ok && _bt.IsDeviceReady(device.BluetoothAddress))
        {
            ConnectionFeedbackMessage = string.Empty;
            if (string.IsNullOrEmpty(device.Id))
            {
                device.Id = device.BluetoothAddress != 0 ? device.BluetoothAddress.ToString("X12") : Guid.NewGuid().ToString("N");
            }
            device.ContainerId = _bt.GetDeviceContainerId(device.BluetoothAddress);
            if (device.Mappings == null || device.Mappings.Count == 0)
            {
                device.Mappings = RemoteDevice.CreateDefaultMappings(device.ModelType);
            }
            bool hadPhysicalMatch = _config.Current.Devices.Any(d => d.MatchesPhysicalDevice(device));
            var canonical = _config.UpsertDevice(device, select: true, save: true);
            SelectedDevice = canonical;
            _bt.SetDeviceVoiceSettings(canonical);
            foreach (var connectedDevice in DiscoveredDevices)
            {
                connectedDevice.IsConnected = _bt.IsDeviceReady(connectedDevice.BluetoothAddress);
                connectedDevice.ConnectionDisplayState = _bt.GetDeviceConnectionState(connectedDevice.BluetoothAddress);
            }
            if (!hadPhysicalMatch || !DiscoveredDevices.Contains(canonical))
            {
                Reload();
                DevicesChanged?.Invoke();
            }
            else
            {
                SortDiscoveredDevicesInPlace();
            }
        }
        else
        {
            var currentState = _bt.GetDeviceConnectionState(device.BluetoothAddress);
            device.ConnectionDisplayState = currentState == RemoteConnectionDisplayState.Disconnected
                ? RemoteConnectionDisplayState.ConnectionFailed
                : currentState;
            ConnectionFeedbackMessage = string.IsNullOrWhiteSpace(errorMessage)
                ? AppLocalization.Format("Devices_ConnectFailed_Default", device.DisplayName)
                : AppLocalization.Format("Devices_ConnectFailed_Error", device.DisplayName, errorMessage);
            string logDetail = string.IsNullOrWhiteSpace(errorMessage)
                ? "voice service not ready"
                : errorMessage;
            AppLogger.Warn($"DevicesViewModel connect failed for '{device.Name}' (0x{device.BluetoothAddress:X12}): {logDetail}", "DevicesViewModel");
        }
    }

    public bool UpdateDeviceCustomName(RemoteDevice? device, string? rawAlias)
    {
        if (device == null) return false;
        bool changed = _config.UpdateDeviceCustomName(device.Id, rawAlias);
        if (changed)
        {
            DevicesChanged?.Invoke();
        }
        return changed;
    }

    [RelayCommand]
    public void DisconnectDevice(RemoteDevice? device = null)
    {
        if (device == null) return;
        _bt.DisconnectDevice(device.BluetoothAddress);
        device.IsConnected = false;
        device.ConnectionDisplayState = RemoteConnectionDisplayState.Disconnected;
        SortDiscoveredDevicesInPlace();
    }

    private void SortDiscoveredDevicesInPlace()
    {
        var current = new HashSet<RemoteDevice>(DiscoveredDevices);
        var canonical = _config.Current.Devices.Where(current.Contains).ToList();
        foreach (var dev in DiscoveredDevices)
        {
            if (!canonical.Contains(dev)) canonical.Add(dev);
        }
        var ordered = RemoteDeviceNamePolicy.PrioritizeConnected(canonical, d => d.IsConnected);
        for (int targetIndex = 0; targetIndex < ordered.Count; targetIndex++)
        {
            int currentIndex = DiscoveredDevices.IndexOf(ordered[targetIndex]);
            if (currentIndex >= 0 && currentIndex != targetIndex)
            {
                DiscoveredDevices.Move(currentIndex, targetIndex);
            }
        }
    }

    [RelayCommand]
    public async Task ReconnectDeviceAsync(RemoteDevice? device)
    {
        if (device == null) return;
        _bt.DisconnectDevice(device.BluetoothAddress);
        await Task.Delay(250);
        await ConnectDeviceAsync(device);
    }

    public static Func<RemoteDevice, bool>? ConfirmDeviceRemovalHandler { get; set; }

    [RelayCommand]
    public void RemoveDevice(RemoteDevice? device)
    {
        if (device == null) return;

        bool confirmed;
        if (ConfirmDeviceRemovalHandler != null)
        {
            confirmed = ConfirmDeviceRemovalHandler(device);
        }
        else if (IsRunningInTestHost())
        {
            confirmed = true;
        }
        else
        {
            confirmed = ModalConfirmationDialog.ConfirmWarning(
                null,
                AppLocalization.Format("Devices_RemoveConfirm_Message", device.DisplayName),
                AppLocalization.Get("Devices_RemoveConfirm_Title"));
        }

        if (!confirmed) return;

        device.PropertyChanged -= OnDevicePropertyChanged;
        if (device.BluetoothAddress != 0)
        {
            _bt.RemoveDevice(device.BluetoothAddress);
        }
        else if (device.BluetoothAddress == SelectedDevice?.BluetoothAddress || device.IsConnected)
        {
            _bt.DisconnectDevice(device.BluetoothAddress);
        }
        if (SelectedDevice?.MatchesPhysicalDevice(device) == true) SelectedDevice = null;
        for (int i = DiscoveredDevices.Count - 1; i >= 0; i--)
        {
            var entry = DiscoveredDevices[i];
            if (entry.MatchesPhysicalDevice(device) || entry.Id == device.Id)
            {
                entry.PropertyChanged -= OnDevicePropertyChanged;
                DiscoveredDevices.RemoveAt(i);
            }
        }
        _config.Update(cfg =>
        {
            cfg.Devices.RemoveAll(d => d.MatchesPhysicalDevice(device) || d.Id == device.Id);
            if (!string.IsNullOrEmpty(cfg.SelectedDeviceId) &&
                !cfg.Devices.Any(d => string.Equals(d.Id, cfg.SelectedDeviceId, StringComparison.OrdinalIgnoreCase)))
            {
                cfg.SelectedDeviceId = null;
            }
        });
        DevicesChanged?.Invoke();
        OnPropertyChanged(nameof(HasDevices));
    }

    [RelayCommand]
    public void SaveGain(RemoteDevice? device)
    {
        if (device == null) return;
        _bt.SetDeviceVoiceSettings(device);
        lock (_gainSaveLock)
        {
            _hasPendingGainSave = false;
            _gainSaveTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        }
        _config.Save();
    }

    partial void OnSelectedDeviceChanged(RemoteDevice? value)
    {
        if (value != null)
        {
            _bt.SetDeviceVoiceSettings(value);
            if (_isReloading) return;
            _config.Update(cfg =>
            {
                cfg.SelectedDeviceId = value.Id;
                if (value.Mappings == null || value.Mappings.Count == 0)
                {
                    value.Mappings = RemoteDevice.CreateDefaultMappings(value.ModelType);
                }
            });
        }
    }

    internal static bool IsRunningInTestHost()
    {
        string processName = System.Diagnostics.Process.GetCurrentProcess().ProcessName.ToLowerInvariant();
        if (processName.Contains("testhost") || processName.Contains("vstest") || processName.Contains("xunit"))
        {
            return true;
        }

        return AppDomain.CurrentDomain.GetAssemblies()
            .Any(a => a.GetName().Name?.ToLowerInvariant().Contains("xunit") == true ||
                      a.GetName().Name?.ToLowerInvariant().Contains("test") == true);
    }
}

public sealed class IntegrationToolCardViewModel
{
    public TargetInputTool Tool { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Summary { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string DefaultShortcutBadge { get; init; } = string.Empty;
    public string ModeBadge { get; init; } = string.Empty;
    public bool RequiresUsbKeyboard { get; init; }
    public string UsbKeyboardBadge { get; init; } = string.Empty;
    public bool IsSelected { get; init; }
    public bool IsFullWidth { get; init; }

    public override string ToString() => Title;
}

public sealed record VoiceModeShortcutRow(
    string DeviceId,
    string PrefixText,
    IReadOnlyList<VoiceModeShortcut> Shortcuts,
    IReadOnlyList<VoiceModeShortcutSummaryItem> Items)
{
    public override string ToString() => string.Join(" ", Items.Select(i => i.AccessibilityText));
}

public sealed record VoiceModeShortcutSummaryItem(
    bool IsPill,
    string PrefixText = "",
    string ScopeTitle = "",
    string GestureLabel = "",
    string TargetTitle = "",
    VoiceModeShortcut? Shortcut = null)
{
    public string AccessibilityText => IsPill
        ? $"{ScopeTitle} · {GestureLabel} → {TargetTitle}"
        : PrefixText;
}

public sealed class VoiceInputModeCardViewModel
{
    public int Index { get; init; }
    public bool ShowTopDivider => Index > 0;
    public string NumberBadgeText { get; init; } = string.Empty;
    public bool IsActive { get; init; }
    public bool ShowActivateButton => !IsActive;
    public bool CanDelete { get; init; }
    public bool IsInteractive { get; init; } = true;
    public string DisplayName { get; init; } = string.Empty;
    public string CustomName { get; init; } = string.Empty;
    public string DefaultName { get; init; } = string.Empty;
    public bool HasCustomName { get; init; }
    public string ToolAndShortcutSummary { get; init; } = string.Empty;
    public string TriggerModeLabel { get; init; } = string.Empty;
    public bool UsesUsbKeyboard { get; init; }
    public string UsbKeyboardBadge { get; init; } = string.Empty;
    public string ActivateAutomationId => $"integration.activate-mode.{Index}";
    public string EditAutomationId => $"integration.edit-mode.{Index}";
    public string RenameAutomationId => $"integration.rename-mode.{Index}";
    public string DeleteAutomationId => $"integration.delete-mode.{Index}";
    public string ActionsAutomationId => $"integration.mode-actions.{Index}";
    public string ActionsAccessibilityName => $"{AppLocalization.Get("VoiceMode_Actions")} {DisplayName}";

    public override string ToString() => DisplayName;
}

public partial class IntegrationsViewModel : ObservableObject, IDisposable
{
    private readonly ConfigService _config;

    private InputToolConfig EffectiveInputTool =>
        _config.Current.VoiceInputModes.Active is { } active
            ? new InputToolConfig
            {
                Tool = active.Tool,
                TriggerMode = active.TriggerMode,
                Shortcut = active.Shortcut,
                PreferredAudioInputDevice = _config.Current.InputTool.PreferredAudioInputDevice
            }
            : _config.Current.InputTool;

    public TargetInputTool SelectedTool => EffectiveInputTool.Tool;

    public string CurrentToolDisplayName => VoiceInputToolCatalog.Get(SelectedTool).GetDisplayName();

    public ObservableCollection<VoiceInputModeCardViewModel> VoiceModes { get; } = [];
    public ObservableCollection<IntegrationToolCardViewModel> StandardToolCards { get; } = [];
    public ObservableCollection<IntegrationToolCardViewModel> FullWidthToolCards { get; } = [];
    public IReadOnlyList<VoiceModeShortcut> VoiceModeShortcuts { get; private set; } = [];
    public string VoiceModeShortcutsPrefix { get; private set; } = string.Empty;
    public IReadOnlyList<VoiceModeShortcutSummaryItem> VoiceModeShortcutItems { get; private set; } = [];
    public IReadOnlyList<VoiceModeShortcutRow> VoiceModeShortcutRows { get; private set; } = [];
    public bool HasShortcuts => VoiceModeShortcutRows.Count > 0;

    public bool HasVoiceModes => VoiceModes.Count > 0;
    public bool IsVoiceConfigurationBusy => _isVoiceBusy?.Invoke() == true;
    public bool CanAddMode => _config.Current.VoiceInputModes.CanAdd && !IsVoiceConfigurationBusy;
    public string VoiceModesHintText => AppLocalization.Get(HasVoiceModes ? "VoiceMode_Hint" : "VoiceMode_Empty");
    public string CurrentShortcutDisplay => string.IsNullOrWhiteSpace(EffectiveInputTool.Shortcut)
        ? AppLocalization.Get("Common_Unconfigured")
        : EffectiveInputTool.Shortcut;

    public string CurrentTriggerModeDisplay => EffectiveInputTool.TriggerMode == VoiceTriggerMode.HoldToTalk
        ? OnboardingViewModel.HoldShortcutLabel : OnboardingViewModel.TapShortcutLabel;

    public bool UsesUsbKeyboard => InputToolConfig.UsesUsbIp(SelectedTool);

    public bool HasModeCompatibilityWarning =>
        (HasVoiceModes || !string.IsNullOrWhiteSpace(_config.Current.InputTool.Shortcut)) &&
        !VoiceInputToolCatalog.Get(SelectedTool).SupportsTriggerMode(EffectiveInputTool.TriggerMode);

    public string ModeCompatibilityWarningText => !HasModeCompatibilityWarning
        ? string.Empty
        : VoiceInputToolCatalog.Get(SelectedTool).DefaultTriggerMode == VoiceTriggerMode.HoldToTalk
            ? AppLocalization.Format("Integrations_ModeConflict_HoldRequired", CurrentToolDisplayName)
            : AppLocalization.Format("Integrations_ModeConflict_TapRequired", CurrentToolDisplayName);

    public string TransportSummaryText
    {
        get
        {
            if (!UsesUsbKeyboard)
            {
                return AppLocalization.Get("Integrations_Transport_Standard");
            }
            var drv = _getUsbKeyboardDriver?.Invoke();
            if (drv?.NeedsElevation == true)
            {
                return AppLocalization.Get("Integrations_Transport_UsbNeedsAdmin");
            }
            if (drv?.NeedsAttention == true)
            {
                return AppLocalization.Get("Integrations_Transport_UsbNeedsAttention");
            }
            return drv is { IsReady: false } ? drv.StatusMessage : AppLocalization.Get("Integrations_Transport_UsbReady");
        }
    }

    public string InputMethodsFaqUrl => AppLinks.InputMethodsFaqUrl;

    public static Func<VoiceInputMode, bool>? ConfirmVoiceModeRemovalHandler { get; set; }

    private readonly Action<WizardMode>? _openWizard;
    private readonly Action<int?>? _openIntegrationWizard;
    private readonly Action<int>? _activateVoiceMode;
    private readonly Action<int>? _deleteVoiceMode;
    private readonly Func<int, string?, bool>? _renameVoiceMode;
    private readonly Func<bool>? _isVoiceBusy;
    private readonly Func<UsbKeyboardDriverViewModel?>? _getUsbKeyboardDriver;
    private readonly Action<string>? _navigate;
    private readonly Func<RemoteDevice?>? _getSelectedDevice;
    private UsbKeyboardDriverViewModel? _observedUsbKeyboardDriver;

    internal Action<string> OpenUrlAction { get; set; } = AppLinks.OpenExternalUrl;

    public IntegrationsViewModel(
        ConfigService config,
        Action<WizardMode>? openWizard = null,
        Func<UsbKeyboardDriverViewModel?>? getUsbKeyboardDriver = null,
        Action<string>? navigate = null,
        Action<int?>? openIntegrationWizard = null,
        Action<int>? activateVoiceMode = null,
        Action<int>? deleteVoiceMode = null,
        Func<bool>? isVoiceBusy = null,
        Func<RemoteDevice?>? getSelectedDevice = null,
        Func<int, string?, bool>? renameVoiceMode = null)
    {
        _config = config;
        _openWizard = openWizard;
        _openIntegrationWizard = openIntegrationWizard;
        _activateVoiceMode = activateVoiceMode;
        _deleteVoiceMode = deleteVoiceMode;
        _renameVoiceMode = renameVoiceMode;
        _isVoiceBusy = isVoiceBusy;
        _getUsbKeyboardDriver = getUsbKeyboardDriver;
        _navigate = navigate;
        _getSelectedDevice = getSelectedDevice;
        Reload();
    }

    [RelayCommand]
    public void RunWizard()
    {
        var modes = _config.Current.VoiceInputModes;
        if (_openIntegrationWizard != null)
        {
            _openIntegrationWizard(modes.Entries.Count > 0 ? modes.ActiveIndex : 0);
            return;
        }
        _openWizard?.Invoke(WizardMode.Integration);
    }

    [RelayCommand]
    public void AddMode()
    {
        if (!CanAddMode) return;
        int nextIndex = _config.Current.VoiceInputModes.Entries.Count;
        if (_openIntegrationWizard != null)
        {
            _openIntegrationWizard(nextIndex);
            return;
        }
        _openWizard?.Invoke(WizardMode.Integration);
    }

    [RelayCommand]
    public void EditMode(int index)
    {
        if (IsVoiceConfigurationBusy) return;
        var modes = _config.Current.VoiceInputModes;
        if (index < 0 || index >= modes.Entries.Count) return;
        if (_openIntegrationWizard != null)
        {
            _openIntegrationWizard(index);
            return;
        }
        _openWizard?.Invoke(WizardMode.Integration);
    }

    [RelayCommand]
    public void ActivateMode(int index)
    {
        if (IsVoiceConfigurationBusy) return;
        if (_activateVoiceMode != null)
        {
            _activateVoiceMode(index);
            return;
        }
        if (_config.TrySelectVoiceInputMode(index, out _))
        {
            Reload();
        }
    }

    [RelayCommand]
    public void DeleteMode(int index)
    {
        if (IsVoiceConfigurationBusy) return;
        var modes = _config.Current.VoiceInputModes;
        if (index < 0 || index >= modes.Entries.Count) return;
        var target = modes.Entries[index];

        bool confirmed;
        if (ConfirmVoiceModeRemovalHandler != null)
        {
            confirmed = ConfirmVoiceModeRemovalHandler(target);
        }
        else if (DevicesViewModel.IsRunningInTestHost())
        {
            confirmed = true;
        }
        else
        {
            string messageKey = modes.Entries.Count == 1 ? "VoiceMode_RemoveDetail_Last" : "VoiceMode_RemoveDetail";
            confirmed = ModalConfirmationDialog.ConfirmWarning(
                null,
                AppLocalization.Format(messageKey, target.DisplayName),
                AppLocalization.Get("VoiceMode_RemoveTitle"));
        }

        if (!confirmed) return;

        if (_deleteVoiceMode != null)
        {
            _deleteVoiceMode(index);
            return;
        }
        if (_config.TryRemoveVoiceInputMode(index, out _, out _))
        {
            Reload();
        }
    }

    public bool RenameMode(int index, string? rawName)
    {
        if (IsVoiceConfigurationBusy) return false;
        var modes = _config.Current.VoiceInputModes;
        if (index < 0 || index >= modes.Entries.Count) return false;
        if (_renameVoiceMode != null)
        {
            return _renameVoiceMode(index, rawName);
        }
        bool updated = _config.TryUpdateVoiceInputModeName(index, rawName);
        if (updated)
        {
            Reload();
        }
        return updated;
    }

    [RelayCommand]
    public void OpenPermissions() => _navigate?.Invoke("Permissions");

    [RelayCommand]
    public void OpenFaq() => OpenUrlAction(AppLinks.InputMethodsFaqUrl);

    internal void RefreshBusyState()
    {
        bool busy = IsVoiceConfigurationBusy;
        for (int i = 0; i < VoiceModes.Count; i++)
        {
            var card = VoiceModes[i];
            if (card.IsInteractive == !busy) continue;
            VoiceModes[i] = new VoiceInputModeCardViewModel
            {
                Index = card.Index,
                NumberBadgeText = card.NumberBadgeText,
                IsActive = card.IsActive,
                CanDelete = card.CanDelete,
                IsInteractive = !busy,
                DisplayName = card.DisplayName,
                CustomName = card.CustomName,
                DefaultName = card.DefaultName,
                HasCustomName = card.HasCustomName,
                ToolAndShortcutSummary = card.ToolAndShortcutSummary,
                TriggerModeLabel = card.TriggerModeLabel,
                UsesUsbKeyboard = card.UsesUsbKeyboard,
                UsbKeyboardBadge = card.UsbKeyboardBadge
            };
        }
        OnPropertyChanged(nameof(IsVoiceConfigurationBusy));
        OnPropertyChanged(nameof(CanAddMode));
    }

    public void Reload()
    {
        EnsureUsbKeyboardDriverSubscription();
        VoiceModes.Clear();
        StandardToolCards.Clear();
        FullWidthToolCards.Clear();
        var modes = _config.Current.VoiceInputModes;
        bool busy = IsVoiceConfigurationBusy;
        string holdBadge = AppLocalization.Get("Integrations_Badge_Hold");
        string tapBadge = AppLocalization.Get("Integrations_Badge_Tap");
        string usbBadge = AppLocalization.Get("Integrations_Badge_UsbKeyboard");
        for (int i = 0; i < modes.Entries.Count; i++)
        {
            var entry = modes.Entries[i];
            bool usesUsb = InputToolConfig.UsesUsbIp(entry.Tool);
            string defaultName = VoiceInputMode.DefaultName(entry.Tool, entry.Shortcut);
            VoiceModes.Add(new VoiceInputModeCardViewModel
            {
                Index = i,
                NumberBadgeText = (i + 1).ToString(),
                IsActive = i == modes.ActiveIndex,
                CanDelete = true,
                IsInteractive = !busy,
                DisplayName = entry.DisplayName,
                CustomName = entry.Name,
                DefaultName = defaultName,
                HasCustomName = !string.IsNullOrEmpty(entry.Name),
                ToolAndShortcutSummary = defaultName,
                TriggerModeLabel = entry.TriggerMode == VoiceTriggerMode.HoldToTalk ? holdBadge : tapBadge,
                UsesUsbKeyboard = usesUsb,
                UsbKeyboardBadge = usesUsb ? usbBadge : string.Empty
            });
        }

        var selected = SelectedTool;
        bool hasConfiguredTool = HasVoiceModes || !string.IsNullOrWhiteSpace(_config.Current.InputTool.Shortcut);
        foreach (var definition in VoiceInputToolCatalog.All)
        {
            bool isSelected = hasConfiguredTool && definition.Tool == selected;
            bool usesUsb = definition.Transport == VoiceShortcutTransport.UsbIpKeyboard;
            var card = new IntegrationToolCardViewModel
            {
                Tool = definition.Tool,
                Title = definition.GetCardTitle(),
                Summary = definition.GetCardSummary(),
                Description = definition.GetCardDescription(),
                DefaultShortcutBadge = AppLocalization.Format("Integrations_Badge_DefaultShortcutFmt", definition.DefaultShortcut),
                ModeBadge = definition.DefaultTriggerMode == VoiceTriggerMode.HoldToTalk ? holdBadge : tapBadge,
                RequiresUsbKeyboard = usesUsb,
                UsbKeyboardBadge = usesUsb ? usbBadge : string.Empty,
                IsSelected = isSelected,
                IsFullWidth = definition.IsFullWidthCard
            };
            if (card.IsFullWidth)
                FullWidthToolCards.Add(card);
            else
                StandardToolCards.Add(card);
        }

        RefreshVoiceModeShortcuts();

        OnPropertyChanged(nameof(HasVoiceModes));
        OnPropertyChanged(nameof(VoiceModesHintText));
        OnPropertyChanged(nameof(IsVoiceConfigurationBusy));
        OnPropertyChanged(nameof(CanAddMode));
        OnPropertyChanged(nameof(SelectedTool));
        OnPropertyChanged(nameof(CurrentToolDisplayName));
        OnPropertyChanged(nameof(CurrentShortcutDisplay));
        OnPropertyChanged(nameof(CurrentTriggerModeDisplay));
        OnPropertyChanged(nameof(UsesUsbKeyboard));
        OnPropertyChanged(nameof(HasModeCompatibilityWarning));
        OnPropertyChanged(nameof(ModeCompatibilityWarningText));
        OnPropertyChanged(nameof(TransportSummaryText));
        OnPropertyChanged(nameof(InputMethodsFaqUrl));
    }

    public void RefreshVoiceModeShortcuts()
    {
        var devices = _config.Current.Devices;
        IReadOnlyList<RemoteDevice> targetDevices = devices.Count > 0
            ? devices
            : (_getSelectedDevice?.Invoke() is { } selected ? [selected] : []);

        if (!HasVoiceModes || targetDevices.Count == 0)
        {
            VoiceModeShortcutRows = [];
            VoiceModeShortcuts = [];
            VoiceModeShortcutItems = [];
            VoiceModeShortcutsPrefix = AppLocalization.Get("VoiceMode_Shortcuts");
        }
        else
        {
            var perDevice = targetDevices
                .Select(d => (Device: d, Shortcuts: d.GetVoiceModeShortcuts()))
                .ToList();

            if (!perDevice.Any(x => x.Shortcuts.Count > 0))
            {
                VoiceModeShortcutRows = [];
                VoiceModeShortcuts = [];
                VoiceModeShortcutItems = [];
                VoiceModeShortcutsPrefix = AppLocalization.Get("VoiceMode_Shortcuts");
            }
            else
            {
                bool showRemoteName = targetDevices.Count > 1;
                var modes = _config.Current.VoiceInputModes;
                var rows = new List<VoiceModeShortcutRow>(perDevice.Count);
                var allShortcuts = new List<VoiceModeShortcut>();

                foreach (var (device, deviceShortcuts) in perDevice)
                {
                    string prefix = showRemoteName
                        ? AppLocalization.Format("VoiceMode_Shortcuts_Remote", device.DisplayName)
                        : AppLocalization.Get("VoiceMode_Shortcuts");

                    var items = new List<VoiceModeShortcutSummaryItem>(Math.Max(2, deviceShortcuts.Count + 1))
                    {
                        new(IsPill: false, PrefixText: prefix)
                    };

                    if (deviceShortcuts.Count == 0)
                    {
                        items.Add(new VoiceModeShortcutSummaryItem(
                            IsPill: false,
                            PrefixText: AppLocalization.Get("Common_Unconfigured")));
                    }
                    else
                    {
                        foreach (var shortcut in deviceShortcuts)
                        {
                            items.Add(new VoiceModeShortcutSummaryItem(
                                IsPill: true,
                                ScopeTitle: shortcut.ScopeTitle,
                                GestureLabel: shortcut.DisplayLabel,
                                TargetTitle: shortcut.GetTargetTitle(modes),
                                Shortcut: shortcut));
                            allShortcuts.Add(shortcut);
                        }
                    }

                    rows.Add(new VoiceModeShortcutRow(device.Id, prefix, deviceShortcuts, items));
                }

                VoiceModeShortcutRows = rows;
                VoiceModeShortcuts = allShortcuts;
                VoiceModeShortcutsPrefix = rows[0].PrefixText;
                VoiceModeShortcutItems = rows[0].Items;
            }
        }

        OnPropertyChanged(nameof(VoiceModeShortcutRows));
        OnPropertyChanged(nameof(VoiceModeShortcuts));
        OnPropertyChanged(nameof(VoiceModeShortcutsPrefix));
        OnPropertyChanged(nameof(VoiceModeShortcutItems));
        OnPropertyChanged(nameof(HasShortcuts));
        OnPropertyChanged(nameof(VoiceModesHintText));
    }

    internal void RefreshLocalization() => Reload();

    private void EnsureUsbKeyboardDriverSubscription()
    {
        var current = _getUsbKeyboardDriver?.Invoke();
        if (ReferenceEquals(_observedUsbKeyboardDriver, current)) return;
        if (_observedUsbKeyboardDriver != null)
        {
            _observedUsbKeyboardDriver.PropertyChanged -= OnUsbKeyboardDriverPropertyChanged;
        }
        _observedUsbKeyboardDriver = current;
        if (_observedUsbKeyboardDriver != null)
        {
            _observedUsbKeyboardDriver.PropertyChanged += OnUsbKeyboardDriverPropertyChanged;
        }
    }

    private void OnUsbKeyboardDriverPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(TransportSummaryText));
    }

    public void Dispose()
    {
        if (_observedUsbKeyboardDriver != null)
        {
            _observedUsbKeyboardDriver.PropertyChanged -= OnUsbKeyboardDriverPropertyChanged;
            _observedUsbKeyboardDriver = null;
        }
    }
}

public partial class EnvironmentViewModel : ObservableObject
{
    public UsbKeyboardDriverViewModel? UsbKeyboardDriver { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DriverStatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(DriverStatusBadgeColor))]
    [NotifyPropertyChangedFor(nameof(DriverStatusBadgeBgColor))]
    [NotifyPropertyChangedFor(nameof(DriverStatusBadgeBorderColor))]
    [NotifyPropertyChangedFor(nameof(CanInstallCable))]
    [NotifyPropertyChangedFor(nameof(ShowCableActionSection))]
    [NotifyCanExecuteChangedFor(nameof(InstallCableCommand))]
    private DriverReadinessStatus _driverStatus;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DriverStatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(DriverStatusBadgeColor))]
    [NotifyPropertyChangedFor(nameof(DriverStatusBadgeBgColor))]
    [NotifyPropertyChangedFor(nameof(DriverStatusBadgeBorderColor))]
    private CableOutputReadiness _cableOutputStatus = CableOutputReadiness.Unknown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCableActionSection))]
    private string _cableInstallMessage = string.Empty;

    public bool CanInstallCable => DriverStatus == DriverReadinessStatus.NotInstalled;

    public bool ShowCableActionSection => CanInstallCable || !string.IsNullOrWhiteSpace(CableInstallMessage);

    [RelayCommand(CanExecute = nameof(CanInstallCable))]
    private async Task InstallCableAsync()
    {
        CableInstallMessage = await VbCableInstaller.InstallAsync(new Progress<string>(message => CableInstallMessage = message));
        RefreshStatus();
    }

    public string DriverStatusBadgeText => DriverStatus switch
    {
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Disabled => AppLocalization.Get("Env_Badge_OutputDisabled"),
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Missing => AppLocalization.Get("Env_Badge_OutputMissing"),
        DriverReadinessStatus.Ready => AppLocalization.Get("Env_Badge_Ready"),
        DriverReadinessStatus.NotInstalled => AppLocalization.Get("Env_Badge_NotInstalled"),
        DriverReadinessStatus.Disabled => AppLocalization.Get("Env_Badge_Disabled"),
        DriverReadinessStatus.RebootRequired => AppLocalization.Get("Env_Badge_RebootRequired"),
        _ => AppLocalization.Get("Env_Badge_InitFailed")
    };

    public string DriverStatusBadgeColor => DriverStatus switch
    {
        DriverReadinessStatus.Ready when CableOutputStatus is CableOutputReadiness.Disabled or CableOutputReadiness.Missing => "#FFB347",
        DriverReadinessStatus.Ready => "#44FF88",
        DriverReadinessStatus.Disabled or DriverReadinessStatus.RebootRequired => "#FFB347",
        _ => "#FF6666"
    };

    public string DriverStatusBadgeBgColor => DriverStatus switch
    {
        DriverReadinessStatus.Ready when CableOutputStatus is CableOutputReadiness.Disabled or CableOutputReadiness.Missing => "#3D2E18",
        DriverReadinessStatus.Ready => "#1C3827",
        DriverReadinessStatus.Disabled or DriverReadinessStatus.RebootRequired => "#3D2E18",
        _ => "#3D1818"
    };

    public string DriverStatusBadgeBorderColor => DriverStatus switch
    {
        DriverReadinessStatus.Ready when CableOutputStatus is CableOutputReadiness.Disabled or CableOutputReadiness.Missing => "#8A5A1A",
        DriverReadinessStatus.Ready => "#2D6A42",
        DriverReadinessStatus.Disabled or DriverReadinessStatus.RebootRequired => "#8A5A1A",
        _ => "#8A2D2D"
    };

    public bool IsAdministrator => _isAdministrator();

    public string AdminStatusBadgeText => AppLocalization.Get(IsAdministrator ? "Env_Admin_Badge_Admin" : "Env_Admin_Badge_User");

    public string AdminStatusBadgeColor => IsAdministrator ? "#44FF88" : "#FFB347";

    public string AdminStatusBadgeBgColor => IsAdministrator ? "#1C3827" : "#3D2E18";

    public string AdminStatusBadgeBorderColor => IsAdministrator ? "#2D6A42" : "#8A5A1A";

    public string AdminStatusDescription => AppLocalization.Get(IsAdministrator ? "Env_Admin_Desc_Admin" : "Env_Admin_Desc_User");

    private readonly Func<bool> _isAdministrator;

    [ObservableProperty]
    private string _statusDescription = string.Empty;

    public EnvironmentViewModel()
        : this(BluetoothAdapterHelper.IsAdministrator)
    {
    }

    internal EnvironmentViewModel(Func<bool> isAdministrator)
    {
        _isAdministrator = isAdministrator;
        RefreshStatus();
    }

    internal Action? RestartApplicationAsAdministrator { get; init; }

    [RelayCommand]
    public void RestartAsAdministrator()
    {
        if (RestartApplicationAsAdministrator is { } restart)
        {
            restart();
            return;
        }

        if (BluetoothAdapterHelper.RestartAppAsAdministrator())
        {
            if (System.Windows.Application.Current is App app)
            {
                app.ExitApplication();
                return;
            }
            if (System.Windows.Application.Current?.MainWindow is Views.MainWindow mw)
            {
                mw.IsExplicitExit = true;
            }
            System.Windows.Application.Current?.Shutdown();
        }
    }

    private bool _isRefreshingDriverStatus;

    internal Action? RetryFailedButtonCapture { get; init; }

    [RelayCommand]
    private void RefreshStatusFromPage()
    {
        _ = UsbKeyboardDriver?.CheckAsync();
        RetryFailedButtonCapture?.Invoke();
        RefreshStatus();
    }

    public void RefreshStatus()
    {
        // Auditing activates every audio endpoint, which costs seconds on some machines.
        // Render the last known state now and refresh it off the UI thread.
        if (VirtualAudioAuditor.TryGetCachedStatus(out DriverReadinessStatus cachedStatus, out CableOutputReadiness cachedOutput))
        {
            DriverStatus = cachedStatus;
            CableOutputStatus = cachedOutput;
        }

        ApplyDriverStatus();
        RefreshWudfTapAssetStatus();
        if (_isRefreshingDriverStatus) return;
        _isRefreshingDriverStatus = true;

        _ = Task.Run(() =>
        {
            VirtualAudioAuditor.AuditCableInputDevice(forceRefresh: true);
            VirtualAudioAuditor.TryGetCachedStatus(out var status, out var outputStatus);
            RunOnUiThread(() =>
            {
                _isRefreshingDriverStatus = false;
                DriverStatus = status;
                CableOutputStatus = outputStatus;
                ApplyDriverStatus();
            });
        });
    }

    private static void RunOnUiThread(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    private void ApplyDriverStatus()
    {
        StatusDescription = DriverStatus switch
        {
            DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Disabled =>
                AppLocalization.Get("Env_Driver_Desc_OutputDisabled"),
            DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Missing =>
                AppLocalization.Get("Env_Driver_Desc_OutputMissing"),
            DriverReadinessStatus.Ready => AppLocalization.Get("Env_Driver_Desc_Ready"),
            DriverReadinessStatus.NotInstalled => AppLocalization.Get("Env_Driver_Desc_NotInstalled"),
            DriverReadinessStatus.Disabled => AppLocalization.Get("Env_Driver_Desc_Disabled"),
            DriverReadinessStatus.RebootRequired => AppLocalization.Get("Env_Driver_Desc_RebootRequired"),
            _ => AppLocalization.Get("Env_Driver_Desc_Error")
        };
        OnPropertyChanged(nameof(DriverStatusBadgeText));
        OnPropertyChanged(nameof(IsAdministrator));
        OnPropertyChanged(nameof(AdminStatusBadgeText));
        OnPropertyChanged(nameof(AdminStatusBadgeColor));
        OnPropertyChanged(nameof(AdminStatusBadgeBgColor));
        OnPropertyChanged(nameof(AdminStatusBadgeBorderColor));
        OnPropertyChanged(nameof(AdminStatusDescription));
        RefreshWudfTapLocalization();
    }

    internal void RefreshLocalization() => ApplyDriverStatus();
}

public partial class SettingsViewModel : ObservableObject
{
    private readonly ConfigService _config;
    private readonly Action<WizardMode>? _openWizard;

    private bool _launchAtStartup;
    public bool LaunchAtStartup
    {
        get => _launchAtStartup;
        set
        {
            if (SetProperty(ref _launchAtStartup, value))
            {
                bool effective = StartupService.SetLaunchAtStartup(value)
                    ? value
                    : StartupService.IsLaunchAtStartupEnabled();
                if (effective != _launchAtStartup)
                {
                    SetProperty(ref _launchAtStartup, effective, nameof(LaunchAtStartup));
                }
                _config.Update(cfg => cfg.LaunchAtStartup = effective);
                PreferencesChanged?.Invoke();
            }
        }
    }

    private bool _minimizeToTrayOnClose;
    public bool MinimizeToTrayOnClose
    {
        get => _minimizeToTrayOnClose;
        set
        {
            if (SetProperty(ref _minimizeToTrayOnClose, value))
            {
                _config.Update(cfg => cfg.MinimizeToTrayOnClose = value);
                PreferencesChanged?.Invoke();
            }
        }
    }

    private bool _diagnosticLoggingEnabled;
    public bool DiagnosticLoggingEnabled
    {
        get => _diagnosticLoggingEnabled;
        set
        {
            if (SetProperty(ref _diagnosticLoggingEnabled, value))
            {
                AppLogger.SetEnabled(value);
                _config.Update(cfg => cfg.DiagnosticLoggingEnabled = value);
                PreferencesChanged?.Invoke();
            }
        }
    }

    private bool _hideAllActionFeedback;
    public bool HideAllActionFeedback
    {
        get => _hideAllActionFeedback;
        set
        {
            if (SetProperty(ref _hideAllActionFeedback, value))
            {
                OnPropertyChanged(nameof(IsSuccessActionFeedbackToggleEnabled));
                OnPropertyChanged(nameof(ActionFeedbackMode));
                _config.Update(cfg => cfg.HideAllActionFeedback = value);
                PreferencesChanged?.Invoke();
            }
        }
    }

    private bool _hideSuccessActionFeedback;
    public bool HideSuccessActionFeedback
    {
        get => _hideSuccessActionFeedback;
        set
        {
            if (SetProperty(ref _hideSuccessActionFeedback, value))
            {
                OnPropertyChanged(nameof(ActionFeedbackMode));
                _config.Update(cfg => cfg.HideSuccessActionFeedback = value);
                PreferencesChanged?.Invoke();
            }
        }
    }

    public bool IsSuccessActionFeedbackToggleEnabled => !HideAllActionFeedback;

    public ActionFeedbackDisplayMode ActionFeedbackMode
    {
        get => ActionFeedbackDisplayModeHelper.FromFlags(_hideAllActionFeedback, _hideSuccessActionFeedback);
        set => ActionFeedbackSyncHelper.ApplyMode(value, ref _hideAllActionFeedback, ref _hideSuccessActionFeedback, _config, OnPropertyChanged, PreferencesChanged);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AppVersionDisplay))]
    private string _appVersion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogDirectoryDisplay))]
    private string _logDirectoryPath;

    public string AppVersionDisplay => AppLocalization.Format("Settings_CurrentVersionFormat", AppVersion);
    public string LogDirectoryDisplay => AppLocalization.Format("About_DiagPathFormat", LogDirectoryPath);

    public SettingsViewModel(ConfigService config, Action<WizardMode>? openWizard = null)
    {
        _config = config;
        _openWizard = openWizard;
        _launchAtStartup = StartupService.IsLaunchAtStartupEnabled();
        _minimizeToTrayOnClose = _config.Current.MinimizeToTrayOnClose;
        _diagnosticLoggingEnabled = _config.Current.DiagnosticLoggingEnabled;
        _hideAllActionFeedback = _config.Current.HideAllActionFeedback;
        _hideSuccessActionFeedback = _config.Current.HideSuccessActionFeedback;
        LogDirectoryPath = AppLogger.LogDirectory;
        AppVersion = AboutViewModel.ResolveAppVersion();
    }

    public SettingsViewModel(ConfigService config, Action openOnboarding)
        : this(config, mode => openOnboarding())
    {
    }

    public event Action? PreferencesChanged;

    internal void SyncFromConfig()
    {
        bool launch = StartupService.IsLaunchAtStartupEnabled();
        SetProperty(ref _launchAtStartup, launch, nameof(LaunchAtStartup));
        SetProperty(ref _minimizeToTrayOnClose, _config.Current.MinimizeToTrayOnClose, nameof(MinimizeToTrayOnClose));
        SetProperty(ref _diagnosticLoggingEnabled, _config.Current.DiagnosticLoggingEnabled, nameof(DiagnosticLoggingEnabled));
        ActionFeedbackSyncHelper.SyncFromConfig(ref _hideAllActionFeedback, ref _hideSuccessActionFeedback, _config, OnPropertyChanged);
    }

    [RelayCommand]
    public void RerunWizard()
    {
        _openWizard?.Invoke(WizardMode.Full);
    }

    [RelayCommand]
    public void OpenLogFolder()
    {
        OpenLogFolderWithPrompt();
    }

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(AppVersionDisplay));
        OnPropertyChanged(nameof(LogDirectoryDisplay));
    }

    internal static void OpenLogFolderWithPrompt()
    {
        if (!AppLogger.OpenLogFolder() && System.Windows.Application.Current != null)
        {
            System.Windows.MessageBox.Show(
                AppLocalization.Get("Settings_NoLogMessage"),
                AppLocalization.Get("Settings_NoLogTitle"),
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
        }
    }
}

public sealed record VoiceAutoStopChoice(int Minutes, string Label);

public partial class GeneralViewModel : ObservableObject, IDisposable
{
    private readonly ConfigService _config;
    private readonly IBluetoothManager _bt;
    private readonly Action<WizardMode> _openWizard;
    private readonly Action<string> _navigate;
    private readonly Action<ulong, bool, string> _connectionChangedHandler;
    private readonly Action<ulong, RemoteConnectionDisplayState> _connectionDisplayStateChangedHandler;
    private int _currentTipIndex;
    internal Action<string> OpenUrlAction { get; set; } = AppLinks.OpenExternalUrl;

    public string AppLanguage
    {
        get => AppLocalization.NormalizeLanguageCode(_config.Current.Language);
        set
        {
            string normalized = AppLocalization.NormalizeLanguageCode(value);
            if (string.Equals(normalized, AppLanguage, StringComparison.Ordinal)) return;
            _config.Update(config => config.Language = normalized);
            AppLocalization.SetLanguage(normalized);
            OnPropertyChanged();
        }
    }

    public ColorMode ColorMode
    {
        get => _config.Current.ColorMode;
        set
        {
            if (!Enum.IsDefined(value) || value == ColorMode) return;
            _config.Update(config => config.ColorMode = value);
            OnPropertyChanged();
            ColorModeChanged?.Invoke();
        }
    }

    internal event Action? ColorModeChanged;

    private bool _launchAtStartup;
    public bool LaunchAtStartup
    {
        get => _launchAtStartup;
        set
        {
            if (SetProperty(ref _launchAtStartup, value))
            {
                bool effective = StartupService.SetLaunchAtStartup(value)
                    ? value
                    : StartupService.IsLaunchAtStartupEnabled();
                if (effective != _launchAtStartup)
                {
                    SetProperty(ref _launchAtStartup, effective, nameof(LaunchAtStartup));
                }
                _config.Update(cfg => cfg.LaunchAtStartup = effective);
                PreferencesChanged?.Invoke();
            }
        }
    }

    private bool _minimizeToTrayOnClose;
    public bool MinimizeToTrayOnClose
    {
        get => _minimizeToTrayOnClose;
        set
        {
            if (SetProperty(ref _minimizeToTrayOnClose, value))
            {
                _config.Update(cfg => cfg.MinimizeToTrayOnClose = value);
                PreferencesChanged?.Invoke();
            }
        }
    }

    private bool _hideAllActionFeedback;
    public bool HideAllActionFeedback
    {
        get => _hideAllActionFeedback;
        set
        {
            if (SetProperty(ref _hideAllActionFeedback, value))
            {
                OnPropertyChanged(nameof(IsSuccessActionFeedbackToggleEnabled));
                OnPropertyChanged(nameof(ActionFeedbackMode));
                _config.Update(cfg => cfg.HideAllActionFeedback = value);
                PreferencesChanged?.Invoke();
            }
        }
    }

    private bool _hideSuccessActionFeedback;
    public bool HideSuccessActionFeedback
    {
        get => _hideSuccessActionFeedback;
        set
        {
            if (SetProperty(ref _hideSuccessActionFeedback, value))
            {
                OnPropertyChanged(nameof(ActionFeedbackMode));
                _config.Update(cfg => cfg.HideSuccessActionFeedback = value);
                PreferencesChanged?.Invoke();
            }
        }
    }

    public bool IsSuccessActionFeedbackToggleEnabled => !HideAllActionFeedback;

    public ActionFeedbackDisplayMode ActionFeedbackMode
    {
        get => ActionFeedbackDisplayModeHelper.FromFlags(_hideAllActionFeedback, _hideSuccessActionFeedback);
        set => ActionFeedbackSyncHelper.ApplyMode(value, ref _hideAllActionFeedback, ref _hideSuccessActionFeedback, _config, OnPropertyChanged, PreferencesChanged);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PermissionsReady))]
    [NotifyPropertyChangedFor(nameof(PermissionsStatusText))]
    [NotifyPropertyChangedFor(nameof(PermissionsStatusBrush))]
    [NotifyPropertyChangedFor(nameof(PermissionsBadgeBackground))]
    [NotifyPropertyChangedFor(nameof(PermissionsBorderBrush))]
    [NotifyPropertyChangedFor(nameof(PermissionsIcon))]
    [NotifyPropertyChangedFor(nameof(PermissionsSummary))]
    private DriverReadinessStatus _driverStatus = VirtualAudioAuditor.TryGetCachedStatus(out DriverReadinessStatus cachedDriverStatus, out _) ? cachedDriverStatus : DriverReadinessStatus.NotInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PermissionsReady))]
    [NotifyPropertyChangedFor(nameof(PermissionsStatusText))]
    [NotifyPropertyChangedFor(nameof(PermissionsStatusBrush))]
    [NotifyPropertyChangedFor(nameof(PermissionsBadgeBackground))]
    [NotifyPropertyChangedFor(nameof(PermissionsBorderBrush))]
    [NotifyPropertyChangedFor(nameof(PermissionsIcon))]
    [NotifyPropertyChangedFor(nameof(PermissionsSummary))]
    private CableOutputReadiness _cableOutputStatus = VirtualAudioAuditor.GetCableOutputStatus();

    private EnvironmentViewModel? _permissionDetails;

    internal void ObservePermissionDetails(EnvironmentViewModel details)
    {
        _permissionDetails = details;
        DriverStatus = details.DriverStatus;
        CableOutputStatus = details.CableOutputStatus;
        details.PropertyChanged += OnPermissionDetailsChanged;
        if (details.UsbKeyboardDriver is { } keyboard)
            keyboard.PropertyChanged += OnPermissionDetailsChanged;
        NotifyPermissionsSummaryChanged();
    }

    private void OnPermissionDetailsChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (sender is EnvironmentViewModel details)
        {
            if (args.PropertyName == nameof(EnvironmentViewModel.DriverStatus)) DriverStatus = details.DriverStatus;
            if (args.PropertyName == nameof(EnvironmentViewModel.CableOutputStatus)) CableOutputStatus = details.CableOutputStatus;
        }

        if (args.PropertyName is nameof(EnvironmentViewModel.IsAdministrator)
            or nameof(EnvironmentViewModel.WudfInjectionNeedsAttention)
            or nameof(EnvironmentViewModel.WudfStatusBadgeText)
            or nameof(EnvironmentViewModel.HasWudfDevices)
            or nameof(EnvironmentViewModel.ShowIncompleteInstallSection)
            or nameof(UsbKeyboardDriverViewModel.IsReady)
            or nameof(UsbKeyboardDriverViewModel.StatusMessage)
            or nameof(UsbKeyboardDriverViewModel.NeedsAttention)
            or nameof(UsbKeyboardDriverViewModel.StatusBadgeText)
            or nameof(UsbKeyboardDriverViewModel.NeedsElevation))
            NotifyPermissionsSummaryChanged();
    }

    private void NotifyPermissionsSummaryChanged()
    {
        OnPropertyChanged(nameof(PermissionsReady));
        OnPropertyChanged(nameof(PermissionsStatusText));
        OnPropertyChanged(nameof(PermissionsStatusBrush));
        OnPropertyChanged(nameof(PermissionsBadgeBackground));
        OnPropertyChanged(nameof(PermissionsBorderBrush));
        OnPropertyChanged(nameof(PermissionsIcon));
        OnPropertyChanged(nameof(PermissionsSummary));
    }

    private bool AudioPermissionsReady => DriverStatus == DriverReadinessStatus.Ready &&
        CableOutputStatus is CableOutputReadiness.Active or CableOutputReadiness.Unknown;
    private bool KeyboardNeedsAttention => _permissionDetails?.UsbKeyboardDriver?.IsReady == false;
    private bool AdminNeedsAttention => _permissionDetails is { IsAdministrator: false };
    private bool WudfNeedsAttention => _permissionDetails?.WudfInjectionNeedsAttention == true;

    public bool PermissionsReady => AudioPermissionsReady && !AdminNeedsAttention && !KeyboardNeedsAttention && !WudfNeedsAttention;
    public string PermissionsStatusText => PermissionsReady
        ? AppLocalization.Get("General_Perm_Ready")
        : AudioPermissionsReady
            ? AdminNeedsAttention || _permissionDetails?.UsbKeyboardDriver?.NeedsElevation == true
                ? AppLocalization.Get("General_Perm_Pending")
                : WudfNeedsAttention
                    ? AppLocalization.Get("General_Perm_WudfInjection")
                    : KeyboardNeedsAttention
                        ? AppLocalization.Get(_permissionDetails?.UsbKeyboardDriver?.NeedsAttention == true
                            ? "General_Perm_UsbKeyboard"
                            : "UsbKeyboard_Badge_Starting")
                        : AppLocalization.Get("General_Perm_Pending")
            : DriverStatus switch
            {
                DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Disabled => AppLocalization.Get("Env_Badge_OutputDisabled"),
                DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Missing => AppLocalization.Get("Env_Badge_OutputMissing"),
                DriverReadinessStatus.Ready => AppLocalization.Get("General_Perm_DriverReady"),
                DriverReadinessStatus.Disabled => AppLocalization.Get("General_Perm_DeviceDisabled"),
                DriverReadinessStatus.RebootRequired => AppLocalization.Get("Env_Badge_RebootRequired"),
                _ => AppLocalization.Get("General_Perm_MissingDriver")
            };
    public string PermissionsStatusBrush => PermissionsReady ? "#44FF88" : "#FFAA33";
    public string PermissionsBadgeBackground => PermissionsReady ? "#1C3827" : "#332200";
    public string PermissionsBorderBrush => PermissionsReady ? "#2D6A42" : "#664400";
    public string PermissionsIcon => PermissionsReady ? "✓" : "⚠";
    public string PermissionsSummary
    {
        get
        {
            if (PermissionsReady) return AppLocalization.Get("General_Perm_Summary_Ready");
            if (!AudioPermissionsReady) return AudioPermissionsSummary;

            List<string> pending = [];
            if (AdminNeedsAttention || _permissionDetails?.UsbKeyboardDriver?.NeedsElevation == true)
                pending.Add(AppLocalization.Get("General_Perm_NeedAdmin"));
            else if (KeyboardNeedsAttention)
                pending.Add($"{AppLocalization.Get("UsbKeyboard_Title")} · {_permissionDetails!.UsbKeyboardDriver!.StatusMessage}");
            if (WudfNeedsAttention)
                pending.Add(AppLocalization.Get("General_Perm_WudfInjectionDetail"));
            return string.Join(AppLocalization.Get("General_Perm_ListSeparator"), pending) + AppLocalization.Get("General_Perm_SentenceEnd");
        }
    }

    private string AudioPermissionsSummary => DriverStatus switch
    {
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Disabled =>
            AppLocalization.Get("General_Perm_AudioDisabledOutput"),
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Missing =>
            AppLocalization.Get("General_Perm_AudioMissingOutput"),
        DriverReadinessStatus.Ready => AppLocalization.Get("General_Perm_AudioReady"),
        DriverReadinessStatus.Disabled => AppLocalization.Get("General_Perm_AudioDisabled"),
        DriverReadinessStatus.RebootRequired => AppLocalization.Get("General_Perm_AudioReboot"),
        _ => AppLocalization.Get("General_Perm_AudioMissing")
    };

    public RemoteConnectionDisplayState AggregateRemoteState
    {
        get
        {
            if (_bt.IsConnected) return RemoteConnectionDisplayState.Connected;
            var best = RemoteConnectionDisplayState.Disconnected;
            foreach (var dev in _config.Current.Devices)
            {
                var state = _bt.GetDeviceConnectionState(dev.BluetoothAddress);
                if (state == RemoteConnectionDisplayState.Connected) continue;
                if (GetRemoteStatePriority(state) > GetRemoteStatePriority(best))
                {
                    best = state;
                }
            }
            return best;
        }
    }

    private static int GetRemoteStatePriority(RemoteConnectionDisplayState state) => state switch
    {
        RemoteConnectionDisplayState.Connected => 5,
        RemoteConnectionDisplayState.Connecting => 4,
        RemoteConnectionDisplayState.ConnectionFailed => 3,
        RemoteConnectionDisplayState.WaitingForWake => 2,
        RemoteConnectionDisplayState.Sleeping => 1,
        _ => 0
    };

    public bool RemoteReady => AggregateRemoteState == RemoteConnectionDisplayState.Connected;
    public string RemoteStatusText => AggregateRemoteState switch
    {
        RemoteConnectionDisplayState.Connected => AppLocalization.Get("Common_Connected"),
        RemoteConnectionDisplayState.Connecting => AppLocalization.Get("Common_Connecting"),
        RemoteConnectionDisplayState.Sleeping => AppLocalization.Get("Common_Sleeping"),
        RemoteConnectionDisplayState.WaitingForWake => AppLocalization.Get("Common_WaitingForWake"),
        RemoteConnectionDisplayState.ConnectionFailed => AppLocalization.Get("Common_ConnectionFailed"),
        _ => AppLocalization.Get("Common_Disconnected")
    };
    public string RemoteStatusBrush => AggregateRemoteState switch
    {
        RemoteConnectionDisplayState.Connected => "#44FF88",
        RemoteConnectionDisplayState.Connecting => "#88CCFF",
        RemoteConnectionDisplayState.ConnectionFailed => "#FF6666",
        _ => "#FFAA33"
    };
    public string RemoteBadgeBackground => AggregateRemoteState switch
    {
        RemoteConnectionDisplayState.Connected => "#1C3827",
        RemoteConnectionDisplayState.Connecting => "#1E2836",
        RemoteConnectionDisplayState.ConnectionFailed => "#3D1818",
        _ => "#332200"
    };
    public string RemoteBorderBrush => AggregateRemoteState switch
    {
        RemoteConnectionDisplayState.Connected => "#2D6A42",
        RemoteConnectionDisplayState.Connecting => "#385373",
        RemoteConnectionDisplayState.ConnectionFailed => "#8A2D2D",
        _ => "#664400"
    };
    public string RemoteIcon => AggregateRemoteState switch
    {
        RemoteConnectionDisplayState.Connected => "✓",
        RemoteConnectionDisplayState.Connecting => "…",
        RemoteConnectionDisplayState.ConnectionFailed => "✕",
        _ => "⚠"
    };
    public string RemoteSummary
    {
        get
        {
            if (!_bt.IsConnected)
            {
                return AggregateRemoteState switch
                {
                    RemoteConnectionDisplayState.Connecting => AppLocalization.Get("General_Remote_Connecting"),
                    RemoteConnectionDisplayState.Sleeping => AppLocalization.Get("General_Remote_Sleeping"),
                    RemoteConnectionDisplayState.WaitingForWake => AppLocalization.Get("General_Remote_WaitingForWake"),
                    RemoteConnectionDisplayState.ConnectionFailed => AppLocalization.Get("General_Remote_Failed"),
                    _ => AppLocalization.Get("General_Remote_None")
                };
            }
            int count = _bt.ConnectedDeviceAddresses.Count;
            if (count > 1) return AppLocalization.Format("General_Remote_Multi", count);
            ulong activeAddr = _bt.ConnectedDeviceAddresses.FirstOrDefault();
            if (activeAddr == 0) activeAddr = _bt.ConnectedDeviceAddress;
            var activeDev = activeAddr != 0
                ? _config.Current.Devices.FirstOrDefault(d => d.BluetoothAddress == activeAddr)
                : null;
            string displayName = !string.IsNullOrWhiteSpace(activeDev?.DisplayName)
                ? activeDev.DisplayName
                : _bt.ConnectedDeviceName;
            return !string.IsNullOrEmpty(displayName)
                ? AppLocalization.Format("General_Remote_SingleNamed", displayName)
                : AppLocalization.Get("General_Remote_SingleUnnamed");
        }
    }

    internal void RefreshRemoteStatus()
    {
        OnPropertyChanged(nameof(AggregateRemoteState));
        OnPropertyChanged(nameof(RemoteReady));
        OnPropertyChanged(nameof(RemoteStatusText));
        OnPropertyChanged(nameof(RemoteStatusBrush));
        OnPropertyChanged(nameof(RemoteBadgeBackground));
        OnPropertyChanged(nameof(RemoteBorderBrush));
        OnPropertyChanged(nameof(RemoteIcon));
        OnPropertyChanged(nameof(RemoteSummary));
    }

    internal void RefreshRemoteSummary() => RefreshRemoteStatus();

    public bool IntegrationReady => !string.IsNullOrEmpty(_config.Current.InputTool.Shortcut);
    public string IntegrationStatusText => AppLocalization.Get(IntegrationReady ? "Common_Configured" : "Common_Unconfigured");
    public string IntegrationStatusBrush => IntegrationReady ? "#44FF88" : "#FFAA33";
    public string IntegrationBadgeBackground => IntegrationReady ? "#1C3827" : "#332200";
    public string IntegrationBorderBrush => IntegrationReady ? "#2D6A42" : "#664400";
    public string IntegrationIcon => IntegrationReady ? "✓" : "⚠";
    public string IntegrationSummary
    {
        get
        {
            var active = _config.Current.VoiceInputModes.Active;
            var tool = _config.Current.InputTool;
            TargetInputTool effectiveTool = active?.Tool ?? tool.Tool;
            VoiceTriggerMode effectiveTrigger = active?.TriggerMode ?? tool.TriggerMode;
            string effectiveShortcut = active?.Shortcut ?? tool.Shortcut;
            if (string.IsNullOrWhiteSpace(effectiveShortcut))
                return AppLocalization.Get("VoiceMode_Empty");
            string toolName = effectiveTool switch
            {
                TargetInputTool.WeChatInput => AppLocalization.Get("Integrations_WeChat_Title"),
                TargetInputTool.DoubaoInput => AppLocalization.Get("Integrations_Doubao_Short"),
                TargetInputTool.Chatterfly => AppLocalization.Get("Integrations_Chatterfly_Title"),
                TargetInputTool.Typeless => "Typeless",
                TargetInputTool.WisprFlow => "Wispr Flow",
                TargetInputTool.WindowsDictation => AppLocalization.Get("Integrations_WinDictation_Compact"),
                _ => AppLocalization.Get("Integrations_Custom_Title")
            };
            string mode = AppLocalization.Get(effectiveTrigger == VoiceTriggerMode.HoldToTalk ? "General_Integration_ModeHold" : "General_Integration_ModeTap");
            string summary = $"{toolName} ({mode} · {effectiveShortcut})";
            return active != null && !string.IsNullOrEmpty(active.Name)
                ? $"{active.Name} · {summary}"
                : summary;
        }
    }

    public GeneralViewModel(ConfigService config, IBluetoothManager bt, Action<WizardMode> openWizard, Action<string> navigate)
    {
        _config = config;
        _bt = bt;
        _openWizard = openWizard;
        _navigate = navigate;

        _launchAtStartup = StartupService.IsLaunchAtStartupEnabled();
        _minimizeToTrayOnClose = _config.Current.MinimizeToTrayOnClose;
        _hideAllActionFeedback = _config.Current.HideAllActionFeedback;
        _hideSuccessActionFeedback = _config.Current.HideSuccessActionFeedback;
        _currentTipIndex = GeneralAppTipRotation.NormalizeIndex(_config.Current.NextGeneralTipIndex, GeneralAppTips.All.Count);

        _connectionChangedHandler = (_, _, _) =>
        {
            if (System.Windows.Application.Current?.Dispatcher != null)
            {
                System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(RefreshRemoteStatus));
            }
            else
            {
                RefreshRemoteStatus();
            }
        };
        _connectionDisplayStateChangedHandler = (_, _) =>
        {
            if (System.Windows.Application.Current?.Dispatcher != null)
            {
                System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(RefreshRemoteStatus));
            }
            else
            {
                RefreshRemoteStatus();
            }
        };
        _bt.ConnectionStatusChanged += _connectionChangedHandler;
        _bt.ConnectionDisplayStateChanged += _connectionDisplayStateChangedHandler;
    }

    public GeneralViewModel(ConfigService config, IBluetoothManager bt, Action openOnboarding, Action<string> navigate)
        : this(config, bt, mode => openOnboarding(), navigate)
    {
    }

    public event Action? PreferencesChanged;

    public IReadOnlyList<int> VoiceAutoStopOptions => AppConfig.VoiceAutoStopOptions;

    public IReadOnlyList<VoiceAutoStopChoice> VoiceAutoStopChoices =>
        AppConfig.VoiceAutoStopOptions
            .Select(minutes => new VoiceAutoStopChoice(minutes, AppLocalization.Format("Common_MinutesFormat", minutes)))
            .ToArray();

    public int VoiceAutoStopMinutes
    {
        get => _config.Current.VoiceAutoStopMinutes;
        set
        {
            if (!AppConfig.VoiceAutoStopOptions.Contains(value) || value == VoiceAutoStopMinutes) return;
            _config.Update(cfg => cfg.VoiceAutoStopMinutes = value);
            OnPropertyChanged();
        }
    }

    public void RefreshState()
    {
        SyncFromConfig();
        OnPropertyChanged(nameof(VoiceAutoStopMinutes));

        if (_permissionDetails is { } details) details.RefreshStatus();
        else RefreshAudioStatus();

        NotifyPermissionsSummaryChanged();

        RefreshRemoteStatus();

        OnPropertyChanged(nameof(IntegrationReady));
        OnPropertyChanged(nameof(IntegrationStatusText));
        OnPropertyChanged(nameof(IntegrationStatusBrush));
        OnPropertyChanged(nameof(IntegrationBadgeBackground));
        OnPropertyChanged(nameof(IntegrationBorderBrush));
        OnPropertyChanged(nameof(IntegrationIcon));
        OnPropertyChanged(nameof(IntegrationSummary));
    }

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(AppLanguage));
        OnPropertyChanged(nameof(VoiceAutoStopChoices));
        OnPropertyChanged(nameof(VoiceAutoStopMinutes));
        NotifyPermissionsSummaryChanged();
        OnPropertyChanged(nameof(RemoteStatusText));
        OnPropertyChanged(nameof(RemoteSummary));
        OnPropertyChanged(nameof(IntegrationStatusText));
        OnPropertyChanged(nameof(IntegrationSummary));
        NotifyTipChanged();
    }

    public int CurrentTipIndex => _currentTipIndex;
    public GeneralAppTip CurrentTip =>
        GeneralAppTips.All[GeneralAppTipRotation.NormalizeIndex(_currentTipIndex, GeneralAppTips.All.Count)];
    public string CurrentTipTitle => AppLocalization.Get(CurrentTip.TitleKey);
    public string CurrentTipSummary => AppLocalization.Get(CurrentTip.SummaryKey);
    public string CurrentTipFaqUrl => AppLinks.FaqItem(CurrentTip.FaqAnchor);
    public string TipCounterText =>
        $"{GeneralAppTipRotation.NormalizeIndex(_currentTipIndex, GeneralAppTips.All.Count) + 1}/{GeneralAppTips.All.Count}";

    public void OnPageOpened()
    {
        var (current, nextToStore) = GeneralAppTipRotation.SelectForVisit(
            _config.Current.NextGeneralTipIndex, GeneralAppTips.All.Count);
        _currentTipIndex = current;
        _config.Update(cfg => cfg.NextGeneralTipIndex = nextToStore);
        NotifyTipChanged();
    }

    [RelayCommand]
    public void PreviousTip()
    {
        var (current, nextToStore) = GeneralAppTipRotation.Step(
            _currentTipIndex, -1, GeneralAppTips.All.Count);
        _currentTipIndex = current;
        _config.Update(cfg => cfg.NextGeneralTipIndex = nextToStore);
        NotifyTipChanged();
    }

    [RelayCommand]
    public void NextTip()
    {
        var (current, nextToStore) = GeneralAppTipRotation.Step(
            _currentTipIndex, 1, GeneralAppTips.All.Count);
        _currentTipIndex = current;
        _config.Update(cfg => cfg.NextGeneralTipIndex = nextToStore);
        NotifyTipChanged();
    }

    [RelayCommand]
    public void OpenCurrentTipFaq() => OpenUrlAction(CurrentTipFaqUrl);

    private void NotifyTipChanged()
    {
        OnPropertyChanged(nameof(CurrentTipIndex));
        OnPropertyChanged(nameof(CurrentTip));
        OnPropertyChanged(nameof(CurrentTipTitle));
        OnPropertyChanged(nameof(CurrentTipSummary));
        OnPropertyChanged(nameof(CurrentTipFaqUrl));
        OnPropertyChanged(nameof(TipCounterText));
    }

    private void RefreshAudioStatus()
    {
        if (VirtualAudioAuditor.TryGetCachedStatus(out DriverReadinessStatus cachedDriverStatus, out CableOutputReadiness cachedCableOutput))
        {
            DriverStatus = cachedDriverStatus;
            CableOutputStatus = cachedCableOutput;
        }
        else
        {
            CableOutputStatus = VirtualAudioAuditor.GetCableOutputStatus();
        }
        _ = Task.Run(() =>
        {
            var status = VirtualAudioAuditor.AuditCableInputDevice(forceRefresh: true);
            var outputStatus = VirtualAudioAuditor.GetCableOutputStatus();
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(new Action(() =>
                {
                    DriverStatus = status;
                    CableOutputStatus = outputStatus;
                }));
            }
            else
            {
                DriverStatus = status;
                CableOutputStatus = outputStatus;
            }
        });
    }

    internal void SyncFromConfig()
    {
        bool launch = StartupService.IsLaunchAtStartupEnabled();
        SetProperty(ref _launchAtStartup, launch, nameof(LaunchAtStartup));
        SetProperty(ref _minimizeToTrayOnClose, _config.Current.MinimizeToTrayOnClose, nameof(MinimizeToTrayOnClose));
        ActionFeedbackSyncHelper.SyncFromConfig(ref _hideAllActionFeedback, ref _hideSuccessActionFeedback, _config, OnPropertyChanged);
        OnPropertyChanged(nameof(AppLanguage));
        OnPropertyChanged(nameof(ColorMode));
        OnPropertyChanged(nameof(VoiceAutoStopMinutes));
    }

    public void Dispose()
    {
        if (_permissionDetails is { } details)
        {
            details.PropertyChanged -= OnPermissionDetailsChanged;
            if (details.UsbKeyboardDriver is { } keyboard)
                keyboard.PropertyChanged -= OnPermissionDetailsChanged;
        }

        _bt.ConnectionStatusChanged -= _connectionChangedHandler;
        _bt.ConnectionDisplayStateChanged -= _connectionDisplayStateChangedHandler;
    }

    [RelayCommand]
    public void RerunWizard() => _openWizard(WizardMode.Full);

    [RelayCommand]
    public void GoToPermissions() => _navigate("Permissions");

    [RelayCommand]
    public void GoToDevices() => _navigate("Devices");

    [RelayCommand]
    public void GoToIntegrations() => _navigate("Integrations");
}

public partial class AppIntegrationViewModel : ObservableObject, IDisposable
{
    private readonly ConfigService _config;
    private readonly ICustomIntegrationCaptureService _captureService;
    private readonly Func<AppIntegrationEntry, CancellationToken, Task<AppFocusResult>> _testFocusHandler;

    public ObservableCollection<AppIntegrationEntryViewModel> Entries { get; } = [];
    public Func<AppIntegrationEntryViewModel, string?, string?>? PickNativeVoiceShortcutHandler { get; set; }

    internal event Action? SettingsChanged;

    internal Action<string> OpenUrlAction { get; set; } = AppLinks.OpenExternalUrl;

    public string ApplicationIntegrationFaqUrl => AppLinks.ApplicationIntegrationFaqUrl;

    public AppIntegrationViewModel(ConfigService config)
        : this(config, null, null, null)
    {
    }

    internal AppIntegrationViewModel(
        ConfigService config,
        ICustomIntegrationCaptureService? captureService,
        Func<AppIntegrationEntry, CancellationToken, Task<AppFocusResult>>? testFocusHandler,
        Func<AppIntegrationEntryViewModel, string?, string?>? pickNativeVoiceShortcut = null)
    {
        _config = config;
        _captureService = captureService ?? new CustomIntegrationCaptureService();
        _testFocusHandler = testFocusHandler ?? ((entry, ct) => new AppComposerFocus().TestFocusCustomIntegrationAsync(entry, ct));
        PickNativeVoiceShortcutHandler = pickNativeVoiceShortcut;
        LoadIntegrations();
    }

    [RelayCommand]
    public void OpenFaq() => OpenUrlAction(AppLinks.ApplicationIntegrationFaqUrl);

    public void LoadIntegrations()
    {
        CancelActiveCustomOperations();
        Entries.Clear();
        var sorted = AppIntegrationPolicy.GetSortedEntries(_config.Current);
        foreach (var entry in sorted)
        {
            Entries.Add(CreateEntryViewModel(entry));
        }
    }

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(ApplicationIntegrationFaqUrl));
        // Preserve in-flight recording/testing flags while refreshing display names and sort order.
        var freshById = AppIntegrationPolicy.GetUnifiedEntries(_config.Current)
            .ToDictionary(e => e.Id, StringComparer.Ordinal);
        foreach (var vm in Entries)
        {
            if (freshById.TryGetValue(vm.Id, out var fresh))
            {
                vm.UpdateEntry(fresh);
            }
        }
        SortEntriesInPlace();
    }

    [RelayCommand]
    public void EnableAll()
    {
        _config.Update(cfg => AppIntegrationPolicy.SetAllIntegrations(cfg, enableFocusOnly: true));
        SyncEntriesFromConfig();
        SettingsChanged?.Invoke();
    }

    [RelayCommand]
    public void DisableAll()
    {
        _config.Update(cfg => AppIntegrationPolicy.SetAllIntegrations(cfg, enableFocusOnly: false));
        SyncEntriesFromConfig();
        SettingsChanged?.Invoke();
    }

    public void Dispose()
    {
        CancelActiveCustomOperations();
    }
}

public partial class AboutViewModel : ObservableObject
{
    private readonly ConfigService? _config;
    private readonly Func<WindowsDiagnosticSnapshot>? _diagnosticSnapshotProvider;
    private readonly Action<string> _clipboardWriter;
    private readonly Action? _openNewRemoteProbe;

    private bool _diagnosticLoggingEnabled;
    public bool DiagnosticLoggingEnabled
    {
        get => _diagnosticLoggingEnabled;
        set
        {
            if (SetProperty(ref _diagnosticLoggingEnabled, value))
            {
                AppLogger.SetEnabled(value);
                _config?.Update(cfg => cfg.DiagnosticLoggingEnabled = value);
                PreferencesChanged?.Invoke();
            }
        }
    }

    [ObservableProperty]
    private string _appVersion;

    partial void OnAppVersionChanged(string value)
    {
        OnPropertyChanged(nameof(AvailableReleaseNotes));
        OnPropertyChanged(nameof(HasAvailableReleaseNotes));
        OnPropertyChanged(nameof(AvailableReleaseNotesCountText));
        OnPropertyChanged(nameof(AvailableChangelogUrl));
    }

    public string Architecture => FormatArchitectureDisplay(
        RuntimeInformation.ProcessArchitecture,
        RuntimeInformation.OSArchitecture);

    internal static string FormatArchitectureDisplay(Architecture processArch, Architecture osArch) => processArch switch
    {
        System.Runtime.InteropServices.Architecture.Arm64 => AppLocalization.Get("About_Arch_Arm64"),
        System.Runtime.InteropServices.Architecture.X64 when osArch == System.Runtime.InteropServices.Architecture.Arm64 => AppLocalization.Get("About_Arch_X64OnArm64"),
        System.Runtime.InteropServices.Architecture.X64 => AppLocalization.Get("About_Arch_X64"),
        _ => AppLocalization.Get("About_Arch_X86")
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogDirectoryDisplay))]
    private string _logDirectoryPath;

    public string LogDirectoryDisplay => AppLocalization.Format("About_DiagPathFormat", LogDirectoryPath);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiagnosticCopyStatus))]
    private string _diagnosticCopyStatus = string.Empty;

    [ObservableProperty]
    private string _diagnosticCopyStatusColor = "#44FF88";

    private bool? _lastDiagnosticCopySucceeded;
    private string? _lastDiagnosticCopyError;

    public bool HasDiagnosticCopyStatus => !string.IsNullOrEmpty(DiagnosticCopyStatus);

    public AboutViewModel() : this(null)
    {
    }

    public AboutViewModel(ConfigService? config)
        : this(config, WindowsRelease.FetchAsync, null, null)
    {
    }

    internal AboutViewModel(
        ConfigService? config,
        Func<CancellationToken, Task<WindowsRelease>> fetchRelease,
        Func<WindowsDiagnosticSnapshot>? diagnosticSnapshotProvider = null,
        Action<string>? clipboardWriter = null,
        Action? openNewRemoteProbe = null,
        Func<WindowsRelease, IProgress<double>, CancellationToken, Task>? applyUpdate = null)
    {
        _config = config;
        _fetchRelease = fetchRelease;
        _applyUpdate = applyUpdate;
        _diagnosticSnapshotProvider = diagnosticSnapshotProvider;
        _clipboardWriter = clipboardWriter ?? WriteTextToClipboard;
        _openNewRemoteProbe = openNewRemoteProbe;
        _receiveUpdateNotifications = _config?.Current.ReceiveUpdateNotifications ?? true;
        if (AppSelfUpdater.TakeLastUpdateFailure())
        {
            _updateErrorState = UpdateErrorState.InstallFailed;
            _updateErrorText = FormatUpdateError(_updateErrorState);
        }
        _diagnosticLoggingEnabled = _config?.Current.DiagnosticLoggingEnabled ?? AppLogger.IsEnabled;
        LogDirectoryPath = AppLogger.LogDirectory;
        AppVersion = ResolveAppVersion();
    }

    public event Action? PreferencesChanged;

    internal void SyncFromConfig()
    {
        if (_config != null)
        {
            SetProperty(ref _diagnosticLoggingEnabled, _config.Current.DiagnosticLoggingEnabled, nameof(DiagnosticLoggingEnabled));
        }
    }

    internal static string ResolveAppVersion()
    {
        var infoVer = Assembly.GetEntryAssembly()?
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (!string.IsNullOrEmpty(infoVer))
        {
            string version = infoVer.Split('+')[0];
            return WindowsRelease.ParseVersion(version) is { } releaseVersion
                ? WindowsRelease.FormatTag(releaseVersion)
                : "v" + version;
        }

        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        return ver != null ? $"v{ver.Major}.{ver.Minor}.{ver.Build}" : "v1.0.0";
    }

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(Architecture));
        OnPropertyChanged(nameof(LogDirectoryDisplay));
        OnPropertyChanged(nameof(UpdateBadgeDescription));
        OnPropertyChanged(nameof(CheckUpdatesButtonText));
        OnPropertyChanged(nameof(AvailableVersionText));
        OnPropertyChanged(nameof(AvailablePackageText));
        OnPropertyChanged(nameof(AvailableReleaseNotes));
        OnPropertyChanged(nameof(HasAvailableReleaseNotes));
        OnPropertyChanged(nameof(AvailableReleaseNotesCountText));
        if (_updateCheckState != UpdateCheckState.None)
            UpdateStatus = FormatUpdateState(_updateCheckState);
        if (_updateErrorState != UpdateErrorState.None)
            UpdateErrorText = FormatUpdateError(_updateErrorState);
        if (_lastDiagnosticCopySucceeded == true)
            DiagnosticCopyStatus = AppLocalization.Get("About_CopySuccess");
        else if (_lastDiagnosticCopySucceeded == false && _lastDiagnosticCopyError != null)
            DiagnosticCopyStatus = AppLocalization.Format("About_CopyFailed", _lastDiagnosticCopyError);
    }

    [RelayCommand]
    public void OpenLogFolder()
    {
        SettingsViewModel.OpenLogFolderWithPrompt();
    }

    [RelayCommand]
    public void CopyDiagnosticSummary()
    {
        try
        {
            var snapshot = _diagnosticSnapshotProvider?.Invoke() ?? CreateFallbackDiagnosticSnapshot();
            string payload = snapshot.BuildClipboardText();
            _clipboardWriter(payload);
            AppLogger.Info(snapshot.BuildAuditLog(), "AboutViewModel");
            _lastDiagnosticCopySucceeded = true;
            _lastDiagnosticCopyError = null;
            DiagnosticCopyStatusColor = "#44FF88";
            DiagnosticCopyStatus = AppLocalization.Get("About_CopySuccess");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to copy diagnostic summary to clipboard: {ex.Message}", "AboutViewModel");
            _lastDiagnosticCopySucceeded = false;
            _lastDiagnosticCopyError = ex.Message;
            DiagnosticCopyStatusColor = "#FF6666";
            DiagnosticCopyStatus = AppLocalization.Format("About_CopyFailed", ex.Message);
        }
    }

    private WindowsDiagnosticSnapshot CreateFallbackDiagnosticSnapshot()
    {
        string logPath = AppLogger.CurrentLogFilePath;
        bool logExists = System.IO.File.Exists(logPath);
        long? logSize = logExists ? new System.IO.FileInfo(logPath).Length : null;
        var input = _config?.Current.InputTool;
        var modes = _config?.Current.VoiceInputModes;
        int? activeVoiceModeNumber = modes?.Active == null ? null : modes.ActiveIndex + 1;
        return new WindowsDiagnosticSnapshot(
            AppVersion: AppVersion,
            OsVersion: Environment.OSVersion.VersionString,
            Architecture: Architecture,
            IsAdministrator: BluetoothAdapterHelper.IsAdministrator(),
            RemoteConnected: false,
            ConnectedRemoteCount: 0,
            RemoteModel: "none",
            VirtualMicrophoneStatus: "unknown",
            CableOutputStatus: "unknown",
            WudfTapStatus: "unknown",
            VoiceTool: input?.Tool.ToString() ?? "unselected",
            VoiceTriggerMode: input?.TriggerMode.ToString() ?? "unknown",
            VoiceShortcutName: string.IsNullOrWhiteSpace(input?.Shortcut) ? "unknown" : input.Shortcut,
            PreferredAudioInput: string.IsNullOrWhiteSpace(input?.PreferredAudioInputDevice) ? "default" : input.PreferredAudioInputDevice,
            RuntimeLogEnabled: DiagnosticLoggingEnabled,
            RuntimeLogAvailable: logExists,
            RuntimeLogPath: logPath,
            RuntimeLogSizeBytes: logSize,
            ActiveVoiceModeNumber: activeVoiceModeNumber);
    }

    private static void WriteTextToClipboard(string text)
    {
        Exception? lastError = null;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetDataObject(text, true);
                return;
            }
            catch (Exception ex)
            {
                lastError = ex;
                Thread.Sleep(20);
            }
        }
        throw lastError ?? new InvalidOperationException(AppLocalization.Get("About_ClipboardUnavailable"));
    }

    [RelayCommand]
    public void OpenNewRemoteProbe() => _openNewRemoteProbe?.Invoke();

    [RelayCommand]
    public void OpenWebsite() => AppLinks.OpenExternalUrl(AppLinks.WebsiteUrl);

    [RelayCommand]
    public void OpenGitHub() => AppLinks.OpenExternalUrl(AppLinks.GitHubUrl);

    [RelayCommand]
    public void OpenUrl(string? url) => AppLinks.OpenExternalUrl(url);
}
