// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Platform.Windows.Audio;
using RemoteBuddy.Platform.Windows.Bluetooth;
using RemoteBuddy.Platform.Windows.Input;
using RemoteBuddy.Platform.Windows.Services;

namespace RemoteBuddy.App.ViewModels;

public partial class DevicesViewModel : ObservableObject, IDisposable
{
    private readonly ConfigService _config;
    private readonly IBluetoothManager _bt;
    private readonly Action<WizardMode>? _openWizard;
    private readonly Action<RemoteDevice> _onDeviceDiscovered;
    private readonly Action<ulong, bool, string> _onConnectionChanged;
    private readonly object _gainSaveLock = new();
    private System.Threading.Timer? _gainSaveTimer;
    private bool _hasPendingGainSave;
    private bool _isReloading;
    private bool _disposed;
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

    public DevicesViewModel(ConfigService config, IBluetoothManager bt, Action<WizardMode>? openWizard = null)
    {
        _config = config;
        _bt = bt;
        _openWizard = openWizard;

        foreach (var dev in _config.Current.Devices)
        {
            dev.PropertyChanged += OnDevicePropertyChanged;
            dev.IsConnected = _bt.IsDeviceReady(dev.BluetoothAddress);

            if (string.IsNullOrEmpty(dev.HidDevicePath) && dev.BluetoothAddress != 0)
            {
                var info = HidDeviceReader.FindBestDevice(dev.BluetoothAddress);
                if (info != null)
                {
                    dev.HidDevicePath = info.Path;
                    dev.HidUsagePage = info.UsagePage;
                    dev.HidUsage = info.Usage;
                    dev.HidReportLength = info.InputReportByteLength;
                    dev.HidCaptureStatus = "已就绪 (RawInput & Direct Stream)";
                }
            }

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
                }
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
        _bt.ConnectionStatusChanged += _onConnectionChanged;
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

                if (string.IsNullOrEmpty(dev.HidDevicePath) && dev.BluetoothAddress != 0)
                {
                    var info = HidDeviceReader.FindBestDevice(dev.BluetoothAddress);
                    if (info != null)
                    {
                        dev.HidDevicePath = info.Path;
                        dev.HidUsagePage = info.UsagePage;
                        dev.HidUsage = info.Usage;
                        dev.HidReportLength = info.InputReportByteLength;
                        dev.HidCaptureStatus = "已就绪 (RawInput & Direct Stream)";
                    }
                }

                DiscoveredDevices.Add(dev);
            }
            SelectedDevice = DiscoveredDevices.FirstOrDefault(d => d.Id == _config.Current.SelectedDeviceId);
            if (SelectedDevice != null)
            {
                _bt.SetDeviceVoiceSettings(SelectedDevice);
            }
            OnPropertyChanged(nameof(HasDevices));
            RefreshHardwareDetails();
        }
        finally
        {
            _isReloading = false;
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
        foreach (var device in DiscoveredDevices)
        {
            ulong address = device.BluetoothAddress;
            device.BatteryLevel = _bt.GetBatteryLevel(address);
            var bluetooth = _bt.GetDeviceInformation(address);
            if (address == 0 || bluetooth is { PnpId: not null, ProductVersion: not null })
            {
                device.HardwareInformation = bluetooth;
                continue;
            }

            string addressHex = address.ToString("X12");
            var hid = device.HidDevicePath is { } path && path.Contains(addressHex, StringComparison.OrdinalIgnoreCase)
                ? HidDeviceReader.QueryDeviceInfo(path)
                : null;
            hid ??= HidDeviceReader.FindBestDevice(address);
            device.HardwareInformation = AddHidIdentity(address, bluetooth, hid);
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
        _bt.ConnectedDeviceInformationChanged -= OnConnectedDeviceInformationChanged;
        _bt.BatteryLevelChanged -= OnBatteryLevelChanged;
        foreach (var dev in DiscoveredDevices)
        {
            dev.PropertyChanged -= OnDevicePropertyChanged;
        }
    }

    internal Action<string> OpenUrlAction { get; set; } = AppLinks.OpenExternalUrl;

    [RelayCommand]
    public void AddDevice()
    {
        _openWizard?.Invoke(WizardMode.DeviceOnly);
    }

    [RelayCommand]
    public void OpenDeviceGuide() => OpenUrlAction(AppLinks.DevicesFaqUrl);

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
                connectedDevice.IsConnected = _bt.IsDeviceReady(connectedDevice.BluetoothAddress);
            if (!hadPhysicalMatch || !DiscoveredDevices.Contains(canonical))
            {
                Reload();
                DevicesChanged?.Invoke();
            }
        }
        else
        {
            ConnectionFeedbackMessage = string.IsNullOrWhiteSpace(errorMessage)
                ? $"无法连接「{device.Name}」的蓝牙语音服务。请确保遥控器已配对、电量充足，且未被其他应用或设备独占连接。"
                : $"连接「{device.Name}」失败：{errorMessage}";
            AppLogger.Warn($"DevicesViewModel connect failed for '{device.Name}' (0x{device.BluetoothAddress:X12}): {ConnectionFeedbackMessage}", "DevicesViewModel");
        }
    }

    [RelayCommand]
    public void DisconnectDevice(RemoteDevice? device = null)
    {
        if (device == null) return;
        _bt.DisconnectDevice(device.BluetoothAddress);
        device.IsConnected = false;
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
            var result = System.Windows.MessageBox.Show(
                $"确定要删除设备 “{device.Name}” 吗？\n\n将删除该设备及其在遥控搭子中的按键设置和音量增益，并停止自动连接。\n此操作不会删除 Windows 蓝牙配对；使用“添加设备”时，之前删除的设备仍可再次被发现并添加。",
                "删除此设备？",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question);
            confirmed = result == System.Windows.MessageBoxResult.Yes;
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

public partial class IntegrationsViewModel : ObservableObject
{
    private readonly ConfigService _config;

    public TargetInputTool SelectedTool => _config.Current.InputTool.Tool;

    public string CurrentToolDisplayName => SelectedTool switch
    {
        TargetInputTool.WeChatInput => "微信输入法",
        TargetInputTool.DoubaoInput => "豆包输入法 / 客户端",
        TargetInputTool.Chatterfly => "腾讯 Chatterfly",
        TargetInputTool.Typeless => "Typeless 智能转写",
        TargetInputTool.WisprFlow => "Wispr Flow",
        TargetInputTool.WindowsDictation => "Windows 语音听写 (Win+H)",
        TargetInputTool.Custom => "其他语音工具",
        _ => "其他语音工具"
    };

    public string CurrentShortcutDisplay => string.IsNullOrWhiteSpace(_config.Current.InputTool.Shortcut) ? "未配置" : _config.Current.InputTool.Shortcut;

    public string CurrentTriggerModeDisplay => _config.Current.InputTool.TriggerMode == VoiceTriggerMode.HoldToTalk
        ? OnboardingViewModel.HoldShortcutLabel : OnboardingViewModel.TapShortcutLabel;

    private readonly Action<WizardMode>? _openWizard;

    internal Action<string> OpenUrlAction { get; set; } = AppLinks.OpenExternalUrl;

    public IntegrationsViewModel(ConfigService config, Action<WizardMode>? openWizard = null)
    {
        _config = config;
        _openWizard = openWizard;
        Reload();
    }

    [RelayCommand]
    public void RunWizard() => _openWizard?.Invoke(WizardMode.Integration);

    [RelayCommand]
    public void OpenFaq() => OpenUrlAction(AppLinks.InputMethodsFaqUrl);

    public void Reload()
    {
        OnPropertyChanged(nameof(SelectedTool));
        OnPropertyChanged(nameof(CurrentToolDisplayName));
        OnPropertyChanged(nameof(CurrentShortcutDisplay));
        OnPropertyChanged(nameof(CurrentTriggerModeDisplay));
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
    [NotifyCanExecuteChangedFor(nameof(InstallCableCommand))]
    private DriverReadinessStatus _driverStatus;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DriverStatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(DriverStatusBadgeColor))]
    [NotifyPropertyChangedFor(nameof(DriverStatusBadgeBgColor))]
    [NotifyPropertyChangedFor(nameof(DriverStatusBadgeBorderColor))]
    private CableOutputReadiness _cableOutputStatus = CableOutputReadiness.Unknown;

    [ObservableProperty]
    private string _cableInstallMessage = string.Empty;

    public bool CanInstallCable => DriverStatus == DriverReadinessStatus.NotInstalled;

    [RelayCommand(CanExecute = nameof(CanInstallCable))]
    private async Task InstallCableAsync()
    {
        CableInstallMessage = await VbCableInstaller.InstallAsync(new Progress<string>(message => CableInstallMessage = message));
        RefreshStatus();
    }

    public string DriverStatusBadgeText => DriverStatus switch
    {
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Disabled => "录音端已禁用",
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Missing => "录音端缺失",
        DriverReadinessStatus.Ready => "已就绪",
        DriverReadinessStatus.NotInstalled => "未安装",
        DriverReadinessStatus.Disabled => "已禁用",
        DriverReadinessStatus.RebootRequired => "需重启",
        _ => "初始化失败"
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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EtwStatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(EtwStatusBadgeColor))]
    [NotifyPropertyChangedFor(nameof(EtwStatusBadgeBgColor))]
    [NotifyPropertyChangedFor(nameof(EtwStatusBadgeBorderColor))]
    [NotifyPropertyChangedFor(nameof(EtwStatusDescription))]
    [NotifyPropertyChangedFor(nameof(IsEtwReady))]
    private EtwCaptureStatus _etwStatus = EtwCaptureStatus.Idle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EtwStatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(EtwStatusBadgeColor))]
    [NotifyPropertyChangedFor(nameof(EtwStatusBadgeBgColor))]
    [NotifyPropertyChangedFor(nameof(EtwStatusBadgeBorderColor))]
    [NotifyPropertyChangedFor(nameof(EtwStatusDescription))]
    [NotifyPropertyChangedFor(nameof(IsEtwReady))]
    [NotifyPropertyChangedFor(nameof(BthPortRegistryStatus))]
    [NotifyPropertyChangedFor(nameof(ShowRestartBluetooth))]
    [NotifyCanExecuteChangedFor(nameof(RestartBluetoothCommand))]
    private bool _isEtwStreamSilent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EtwStatusDescription))]
    private bool _etwSilentPersistedAfterBluetoothRestart;

    private bool IsEtwRunningSilent => IsEtwStreamSilent &&
        EtwStatus is EtwCaptureStatus.RunningInProcess or EtwCaptureStatus.RunningElevatedWorker;

    public string EtwStatusBadgeText => IsEtwRunningSilent ? "已启动 · 未收到事件" : EtwStatus switch
    {
        EtwCaptureStatus.RunningInProcess => "就绪 · 主进程",
        EtwCaptureStatus.RunningElevatedWorker => "就绪 · 提权进程",
        EtwCaptureStatus.Starting => "正在启动",
        EtwCaptureStatus.ElevationDeclined => "已拒绝提权",
        EtwCaptureStatus.Disconnected => "已意外断开",
        EtwCaptureStatus.Failed => "启动失败",
        _ => "待机"
    };

    public string EtwStatusBadgeColor => IsEtwRunningSilent ? "#FFB347" : EtwStatus switch
    {
        EtwCaptureStatus.RunningInProcess or EtwCaptureStatus.RunningElevatedWorker => "#44FF88",
        EtwCaptureStatus.Starting => "#88CCFF",
        EtwCaptureStatus.ElevationDeclined or EtwCaptureStatus.Disconnected => "#FFB347",
        EtwCaptureStatus.Failed => "#FF6666",
        _ => "#AAB1BE"
    };

    public string EtwStatusBadgeBgColor => IsEtwRunningSilent ? "#3D2E18" : EtwStatus switch
    {
        EtwCaptureStatus.RunningInProcess or EtwCaptureStatus.RunningElevatedWorker => "#1C3827",
        EtwCaptureStatus.Starting => "#1E2836",
        EtwCaptureStatus.ElevationDeclined or EtwCaptureStatus.Disconnected => "#3D2E18",
        EtwCaptureStatus.Failed => "#3D1818",
        _ => "#25272B"
    };

    public string EtwStatusBadgeBorderColor => IsEtwRunningSilent ? "#8A5A1A" : EtwStatus switch
    {
        EtwCaptureStatus.RunningInProcess or EtwCaptureStatus.RunningElevatedWorker => "#2D6A42",
        EtwCaptureStatus.Starting => "#385373",
        EtwCaptureStatus.ElevationDeclined or EtwCaptureStatus.Disconnected => "#8A5A1A",
        EtwCaptureStatus.Failed => "#8A2D2D",
        _ => "#3E4249"
    };

    public string EtwStatusDescription => IsEtwRunningSilent
        ? (EtwSilentPersistedAfterBluetoothRestart
            ? "ETW 会话已启动，但重启蓝牙适配器后仍未收到任何 BthPort 402 事件。常见于系统多次休眠唤醒后蓝牙驱动事件流停滞，请重启电脑以恢复普通按键捕获。"
            : "ETW 会话已启动，但在遥控器已连接且发生通信后仍未收到任何 BthPort 402 事件。常见于系统长时间运行或休眠唤醒后蓝牙驱动事件流停滞，建议先尝试下方「一键重启蓝牙」，若仍无效请重启电脑。")
        : EtwStatus switch
        {
            EtwCaptureStatus.RunningInProcess => "ETW 正在主进程中捕获遥控器按键。",
            EtwCaptureStatus.RunningElevatedWorker => "ETW 正在独立的提权进程中捕获遥控器按键。",
            EtwCaptureStatus.Starting => "正在启动 ETW 提权捕获工作进程，如弹出 UAC 权限确认请点击“是”。",
            EtwCaptureStatus.ElevationDeclined => "Windows 授权已取消或被拒绝。可以在上方以管理员身份重启，否则部分按键可能无法使用。",
            EtwCaptureStatus.Disconnected => "按键补充捕获已断开。点击「刷新状态」重试。",
            EtwCaptureStatus.Failed => "按键补充捕获未就绪。点击「刷新状态」重试。",
            _ => "ETW 按键捕获尚未启动。"
        };

    public bool IsEtwReady =>
        (EtwStatus is EtwCaptureStatus.RunningInProcess or EtwCaptureStatus.RunningElevatedWorker) && !IsEtwStreamSilent;
    public void UpdateEtwStatus(EtwCaptureStatus status)
    {
        EtwStatus = status;
    }

    public bool IsAdministrator => _isAdministrator();

    public string AdminStatusBadgeText => IsAdministrator ? "管理员" : "普通用户";

    public string AdminStatusBadgeColor => IsAdministrator ? "#44FF88" : "#FFB347";

    public string AdminStatusBadgeBgColor => IsAdministrator ? "#1C3827" : "#3D2E18";

    public string AdminStatusBadgeBorderColor => IsAdministrator ? "#2D6A42" : "#8A5A1A";

    public string AdminStatusDescription => IsAdministrator
        ? "Remote Buddy 当前以管理员身份运行。各项功能的状态见下方。"
        : "Remote Buddy 当前以普通用户身份运行。以下操作在需要时使用管理员权限。";

    private readonly Func<bool> _isAdministrator;
    private readonly Func<bool> _readBthPortRegistry;
    private readonly Func<int> _readBthPortRevision;
    private readonly HashSet<ulong> _remotesWithTruncatedEtwReports = [];
    private readonly HashSet<ulong> _remotesWithStandardButtonCapture = [];
    private int _seenBthPortRevision;
    private bool _hasReadBthPortRegistry;
    private bool _pendingBthPortChanges;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BthPortRegistryStatus))]
    [NotifyPropertyChangedFor(nameof(BthPortRestartNeedsElevation))]
    [NotifyPropertyChangedFor(nameof(ShowRestartBluetooth))]
    [NotifyCanExecuteChangedFor(nameof(RestartBluetoothCommand))]
    private bool _isBthPortRegistryConfigured;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BthPortRegistryStatus))]
    [NotifyPropertyChangedFor(nameof(ShowRestartBluetooth))]
    [NotifyCanExecuteChangedFor(nameof(RestartBluetoothCommand))]
    private bool _bthPortRestartPending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BthPortRegistryStatus))]
    [NotifyPropertyChangedFor(nameof(ShowRestartBluetooth))]
    [NotifyCanExecuteChangedFor(nameof(RestartBluetoothCommand))]
    private bool _hasIncompleteSupplementaryCapture;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BthPortRegistryStatus))]
    private bool _isBthPortCaptureVerified;

    [ObservableProperty]
    private string _bluetoothRestartStatus = string.Empty;

    public string BthPortRegistryStatus => !IsBthPortRegistryConfigured ? "未配置" :
        BthPortRestartPending ? "待生效" :
        HasIncompleteSupplementaryCapture ? "已配置，补充捕获不完整" :
        IsEtwStreamSilent ? "已配置，未收到事件" :
        IsBthPortCaptureVerified ? "已生效" : "已配置，尚未验证";
    public bool BthPortRestartNeedsElevation => !IsBthPortRegistryConfigured && !IsAdministrator;
    public bool ShowRestartBluetooth => !IsBthPortRegistryConfigured
        ? IsAdministrator : BthPortRestartPending || HasIncompleteSupplementaryCapture || IsEtwStreamSilent;

    internal Func<Task<(bool Success, string Message)>> RestartBluetoothAdapter { get; init; } =
        BluetoothAdapterHelper.RestartBluetoothAdapterAsync;
    internal Action? OnBluetoothRestartStarted { get; init; }

    private void RefreshBthPortRegistryStatus()
    {
        bool configured = _readBthPortRegistry();
        int revision = _readBthPortRevision();

        // The elevated capture process can write the settings without changing this process's revision.
        if (configured && (revision != _seenBthPortRevision || (_hasReadBthPortRegistry && !IsBthPortRegistryConfigured)))
        {
            _pendingBthPortChanges = true;
            IsBthPortCaptureVerified = false;
        }
        else if (!configured)
        {
            _pendingBthPortChanges = false;
            IsBthPortCaptureVerified = false;
        }

        _seenBthPortRevision = revision;
        _hasReadBthPortRegistry = true;
        IsBthPortRegistryConfigured = configured;
        UpdateBthPortRestartPending();
    }

    internal void ReportTruncatedEtwButton(ulong address)
    {
        if (_remotesWithTruncatedEtwReports.Add(address))
        {
            IsBthPortCaptureVerified = false;
            UpdateBthPortRestartPending();
        }
    }

    internal void ReportDecodedStandardButton(ulong address)
    {
        if (_remotesWithStandardButtonCapture.Add(address) && _remotesWithTruncatedEtwReports.Contains(address))
            UpdateBthPortRestartPending();
    }

    internal void ForgetButtonCapture(ulong address)
    {
        _remotesWithStandardButtonCapture.Remove(address);
        if (_remotesWithTruncatedEtwReports.Remove(address)) UpdateBthPortRestartPending();
    }

    internal void ReportDecodedEtwButton(ulong address)
    {
        _remotesWithTruncatedEtwReports.Remove(address);
        _pendingBthPortChanges = false;
        ClearEtwStreamSilent();
        IsBthPortCaptureVerified = IsBthPortRegistryConfigured && _remotesWithTruncatedEtwReports.Count == 0;
        UpdateBthPortRestartPending();
    }

    internal void ReportEtwStreamSilent(bool persistedAfterBluetoothRestart = false)
    {
        EtwSilentPersistedAfterBluetoothRestart = persistedAfterBluetoothRestart;
        IsEtwStreamSilent = true;
        IsBthPortCaptureVerified = false;
    }

    internal void ClearEtwStreamSilent()
    {
        EtwSilentPersistedAfterBluetoothRestart = false;
        IsEtwStreamSilent = false;
    }

    private void UpdateBthPortRestartPending()
    {
        HasIncompleteSupplementaryCapture = _remotesWithTruncatedEtwReports.Count > 0;
        BthPortRestartPending = _pendingBthPortChanges ||
            _remotesWithTruncatedEtwReports.Any(address => !_remotesWithStandardButtonCapture.Contains(address));
    }

    partial void OnEtwStatusChanged(EtwCaptureStatus value)
    {
        if (value is not (EtwCaptureStatus.RunningInProcess or EtwCaptureStatus.RunningElevatedWorker))
        {
            ClearEtwStreamSilent();
        }
        RefreshBthPortRegistryStatus();
    }

    internal async Task<(bool Success, string Message)> RestartBthPortAsync()
    {
        OnBluetoothRestartStarted?.Invoke();
        var result = await RestartBluetoothAdapter();
        RefreshBthPortRegistryStatus();
        if (result.Success)
        {
            _pendingBthPortChanges = false;
            _remotesWithTruncatedEtwReports.Clear();
            ClearEtwStreamSilent();
            IsBthPortCaptureVerified = false;
            UpdateBthPortRestartPending();
        }
        return result;
    }

    [RelayCommand(CanExecute = nameof(ShowRestartBluetooth))]
    private async Task RestartBluetoothAsync()
    {
        BluetoothRestartStatus = "正在重启蓝牙适配器…";
        try
        {
            var result = await RestartBthPortAsync();
            BluetoothRestartStatus = result.Message;
        }
        catch (Exception ex)
        {
            AppLogger.Error("Bluetooth adapter restart failed", ex, nameof(EnvironmentViewModel));
            BluetoothRestartStatus = "重启蓝牙适配器失败。";
            RefreshBthPortRegistryStatus();
        }
    }

    [ObservableProperty]
    private string _statusDescription = string.Empty;

    public EnvironmentViewModel()
        : this(BluetoothAdapterHelper.IsAdministrator, BthPortRegistryHelper.IsConfigured, () => BthPortRegistryHelper.ConfigurationRevision)
    {
    }

    internal EnvironmentViewModel(Func<bool> isAdministrator, Func<bool> readBthPortRegistry, Func<int> readBthPortRevision)
    {
        _isAdministrator = isAdministrator;
        _readBthPortRegistry = readBthPortRegistry;
        _readBthPortRevision = readBthPortRevision;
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
        RefreshBthPortRegistryStatus();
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
                "CABLE Input 已就绪，但录音端 CABLE Output 已被禁用。请在 Windows 声音设置中启用“CABLE Output”。",
            DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Missing =>
                "CABLE Input 已就绪，但未检测到录音端 CABLE Output。请检查 Windows 声音设置或重新安装 VB-CABLE。",
            DriverReadinessStatus.Ready => "VB-CABLE 虚拟麦克风已就绪，音频服务工作正常。",
            DriverReadinessStatus.NotInstalled => "未检测到 VB-CABLE。可在这里下载并安装。",
            DriverReadinessStatus.Disabled => "检测到 CABLE Input 虚拟扬声器设备已被禁用。请打开 Windows 声音设置启用 “CABLE Input”。",
            DriverReadinessStatus.RebootRequired => "检测到虚拟声卡安装未完全生效，请重启电脑完成系统音频服务初始化。",
            _ => "虚拟麦克风初始化失败，请在设备管理器中检查设备状态。"
        };
        OnPropertyChanged(nameof(IsAdministrator));
        OnPropertyChanged(nameof(AdminStatusBadgeText));
        OnPropertyChanged(nameof(AdminStatusBadgeColor));
        OnPropertyChanged(nameof(AdminStatusBadgeBgColor));
        OnPropertyChanged(nameof(AdminStatusBadgeBorderColor));
        OnPropertyChanged(nameof(AdminStatusDescription));
        OnPropertyChanged(nameof(BthPortRestartNeedsElevation));
        OnPropertyChanged(nameof(ShowRestartBluetooth));
        RestartBluetoothCommand.NotifyCanExecuteChanged();
    }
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
                StartupService.SetLaunchAtStartup(value);
                _config.Update(cfg => cfg.LaunchAtStartup = value);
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
                _config.Update(cfg => cfg.HideSuccessActionFeedback = value);
                PreferencesChanged?.Invoke();
            }
        }
    }

    public bool IsSuccessActionFeedbackToggleEnabled => !HideAllActionFeedback;

    [ObservableProperty]
    private string _appVersion;

    [ObservableProperty]
    private string _logDirectoryPath;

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
        if (SetProperty(ref _hideAllActionFeedback, _config.Current.HideAllActionFeedback, nameof(HideAllActionFeedback)))
        {
            OnPropertyChanged(nameof(IsSuccessActionFeedbackToggleEnabled));
        }
        SetProperty(ref _hideSuccessActionFeedback, _config.Current.HideSuccessActionFeedback, nameof(HideSuccessActionFeedback));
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

    internal static void OpenLogFolderWithPrompt()
    {
        if (!AppLogger.OpenLogFolder() && System.Windows.Application.Current != null)
        {
            System.Windows.MessageBox.Show(
                "当前已关闭排错日志，尚未生成日志文件。\n如需记录，请先勾选“启用排错日志”。",
                "暂无日志文件",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Information);
        }
    }
}

public partial class GeneralViewModel : ObservableObject, IDisposable
{
    private readonly ConfigService _config;
    private readonly IBluetoothManager _bt;
    private readonly Action<WizardMode> _openWizard;
    private readonly Action<string> _navigate;
    private readonly Action<ulong, bool, string> _connectionChangedHandler;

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
                StartupService.SetLaunchAtStartup(value);
                _config.Update(cfg => cfg.LaunchAtStartup = value);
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
                _config.Update(cfg => cfg.HideSuccessActionFeedback = value);
                PreferencesChanged?.Invoke();
            }
        }
    }

    public bool IsSuccessActionFeedbackToggleEnabled => !HideAllActionFeedback;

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

        if (args.PropertyName is nameof(EnvironmentViewModel.IsEtwReady) or nameof(EnvironmentViewModel.IsEtwStreamSilent)
            or nameof(EnvironmentViewModel.IsBthPortRegistryConfigured)
            or nameof(EnvironmentViewModel.BthPortRestartPending) or nameof(UsbKeyboardDriverViewModel.IsRequired)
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
    private bool KeyboardNeedsAttention => _permissionDetails?.UsbKeyboardDriver?.NeedsElevation == true;
    private bool EtwNeedsAttention => _permissionDetails is { IsEtwReady: false };
    private bool RegistryNeedsAttention => _permissionDetails is { IsBthPortRegistryConfigured: false } or { BthPortRestartPending: true };

    public bool PermissionsReady => AudioPermissionsReady && !KeyboardNeedsAttention && !EtwNeedsAttention && !RegistryNeedsAttention;
    public string PermissionsStatusText => PermissionsReady ? "已就绪" : AudioPermissionsReady ? "待处理" : DriverStatus switch
    {
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Disabled => "录音端已禁用",
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Missing => "录音端缺失",
        DriverReadinessStatus.Ready => "驱动就绪",
        DriverReadinessStatus.Disabled => "设备已禁用",
        DriverReadinessStatus.RebootRequired => "需重启",
        _ => "缺少驱动"
    };
    public string PermissionsStatusBrush => PermissionsReady ? "#44FF88" : "#FFAA33";
    public string PermissionsBadgeBackground => PermissionsReady ? "#1C3827" : "#332200";
    public string PermissionsBorderBrush => PermissionsReady ? "#2D6A42" : "#664400";
    public string PermissionsIcon => PermissionsReady ? "✓" : "⚠";
    public string PermissionsSummary
    {
        get
        {
            if (PermissionsReady) return "按键捕获及当前输入工具所需的权限与驱动均已就绪。";
            if (!AudioPermissionsReady) return AudioPermissionsSummary;

            List<string> pending = [];
            if (KeyboardNeedsAttention)
                pending.Add("当前输入工具需要管理员权限");
            if (EtwNeedsAttention) pending.Add(_permissionDetails?.IsEtwStreamSilent == true ? "BthPort ETW 未收到事件" : "ETW 捕获未就绪");
            if (RegistryNeedsAttention) pending.Add(_permissionDetails?.IsBthPortRegistryConfigured == true ? "BthPort 设置待生效" : "BthPort 注册表未配置");
            return string.Join("、", pending) + "。";
        }
    }

    private string AudioPermissionsSummary => DriverStatus switch
    {
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Disabled =>
            "CABLE Input 已就绪，但录音端 CABLE Output 已被禁用，请在 Windows 声音设置中启用",
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Missing =>
            "CABLE Input 已就绪，但未检测到录音端 CABLE Output，请检查系统录音设备或重新安装 VB-CABLE",
        DriverReadinessStatus.Ready => "VB-CABLE 虚拟麦克风已就绪，音频服务工作正常",
        DriverReadinessStatus.Disabled => "CABLE Input 音频设备已被禁用，请在 Windows 声音设置中启用",
        DriverReadinessStatus.RebootRequired => "VB-CABLE 安装尚未完成，请重启系统完成初始化",
        _ => "未检测到 VB-CABLE 虚拟音频驱动，请进入检查并安装"
    };

    public bool RemoteReady => _bt.IsConnected;
    public string RemoteStatusText => RemoteReady ? "已连接" : "未连接";
    public string RemoteStatusBrush => RemoteReady ? "#44FF88" : "#FFAA33";
    public string RemoteBadgeBackground => RemoteReady ? "#1C3827" : "#332200";
    public string RemoteBorderBrush => RemoteReady ? "#2D6A42" : "#664400";
    public string RemoteIcon => RemoteReady ? "✓" : "⚠";
    public string RemoteSummary
    {
        get
        {
            if (!_bt.IsConnected) return "未连接遥控器";
            int count = _bt.ConnectedDeviceAddresses.Count;
            if (count > 1) return $"已连接 {count} 台遥控器，语音服务就绪";
            return !string.IsNullOrEmpty(_bt.ConnectedDeviceName) ? $"已连接 {_bt.ConnectedDeviceName}，语音服务就绪" : "已连接蓝牙遥控器";
        }
    }

    public bool IntegrationReady => !string.IsNullOrEmpty(_config.Current.InputTool.Shortcut);
    public string IntegrationStatusText => IntegrationReady ? "已配置" : "未配置";
    public string IntegrationStatusBrush => IntegrationReady ? "#44FF88" : "#FFAA33";
    public string IntegrationBadgeBackground => IntegrationReady ? "#1C3827" : "#332200";
    public string IntegrationBorderBrush => IntegrationReady ? "#2D6A42" : "#664400";
    public string IntegrationIcon => IntegrationReady ? "✓" : "⚠";
    public string IntegrationSummary
    {
        get
        {
            var tool = _config.Current.InputTool;
            string toolName = tool.Tool switch
            {
                TargetInputTool.WeChatInput => "微信输入法",
                TargetInputTool.DoubaoInput => "豆包输入法",
                TargetInputTool.Chatterfly => "腾讯 Chatterfly",
                TargetInputTool.Typeless => "Typeless",
                TargetInputTool.WisprFlow => "Wispr Flow",
                TargetInputTool.WindowsDictation => "Windows 听写",
                TargetInputTool.Custom => "其他语音工具",
                _ => "其他语音工具"
            };
            string mode = tool.TriggerMode == VoiceTriggerMode.HoldToTalk ? "长按说话" : "点按切换";
            return $"{toolName} ({mode} · {tool.Shortcut})";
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

        _connectionChangedHandler = (_, _, _) =>
        {
            if (System.Windows.Application.Current?.Dispatcher != null)
            {
                System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(RefreshState));
            }
            else
            {
                RefreshState();
            }
        };
        _bt.ConnectionStatusChanged += _connectionChangedHandler;
    }

    public GeneralViewModel(ConfigService config, IBluetoothManager bt, Action openOnboarding, Action<string> navigate)
        : this(config, bt, mode => openOnboarding(), navigate)
    {
    }

    public event Action? PreferencesChanged;

    public IReadOnlyList<int> VoiceAutoStopOptions => AppConfig.VoiceAutoStopOptions;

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

        OnPropertyChanged(nameof(RemoteReady));
        OnPropertyChanged(nameof(RemoteStatusText));
        OnPropertyChanged(nameof(RemoteStatusBrush));
        OnPropertyChanged(nameof(RemoteBadgeBackground));
        OnPropertyChanged(nameof(RemoteBorderBrush));
        OnPropertyChanged(nameof(RemoteIcon));
        OnPropertyChanged(nameof(RemoteSummary));

        OnPropertyChanged(nameof(IntegrationReady));
        OnPropertyChanged(nameof(IntegrationStatusText));
        OnPropertyChanged(nameof(IntegrationStatusBrush));
        OnPropertyChanged(nameof(IntegrationBadgeBackground));
        OnPropertyChanged(nameof(IntegrationBorderBrush));
        OnPropertyChanged(nameof(IntegrationIcon));
        OnPropertyChanged(nameof(IntegrationSummary));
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
        if (SetProperty(ref _hideAllActionFeedback, _config.Current.HideAllActionFeedback, nameof(HideAllActionFeedback)))
        {
            OnPropertyChanged(nameof(IsSuccessActionFeedbackToggleEnabled));
        }
        SetProperty(ref _hideSuccessActionFeedback, _config.Current.HideSuccessActionFeedback, nameof(HideSuccessActionFeedback));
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

public partial class AppIntegrationItemViewModel : ObservableObject
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;

    [ObservableProperty]
    private bool _isEnabled;

    private readonly Action _onChanged;

    public AppIntegrationItemViewModel(string id, string name, string detail, bool isEnabled, Action onChanged)
    {
        Id = id;
        Name = name;
        Detail = detail;
        _isEnabled = isEnabled;
        _onChanged = onChanged;
    }

    partial void OnIsEnabledChanged(bool value)
    {
        _onChanged.Invoke();
    }
}

public partial class AppIntegrationViewModel : ObservableObject
{
    private readonly ConfigService _config;

    public ObservableCollection<AppIntegrationItemViewModel> Applications { get; } = new();
    internal event Action? SettingsChanged;

    internal Action<string> OpenUrlAction { get; set; } = AppLinks.OpenExternalUrl;

    public AppIntegrationViewModel(ConfigService config)
    {
        _config = config;
        LoadIntegrations();
    }

    [RelayCommand]
    public void OpenFaq() => OpenUrlAction(AppLinks.ApplicationIntegrationFaqUrl);

    public void LoadIntegrations()
    {
        Applications.Clear();
        var map = _config.Current.AppIntegrations ?? new();

        var presets = new (string Id, string Name, string Detail)[]
        {
            ("wechat", "微信 (WeChat)", "打开会话后，尝试聚焦消息输入框"),
            ("antigravity", "Antigravity", "优先聚焦 Antigravity 对话输入框，无缝输入提示词与指令"),
            ("chatgpt", "ChatGPT", "优先聚焦 ChatGPT 桌面客户端对话输入框"),
            ("claude", "Claude", "优先聚焦 Claude 桌面客户端对话输入框"),
            ("deepseek", "DeepSeek", "优先聚焦 DeepSeek 桌面客户端对话输入框"),
            ("workbuddy", "WorkBuddy", "优先聚焦 WorkBuddy 输入框，辅助快速录入与日常沟通")
        };

        foreach (var (id, name, detail) in presets)
        {
            bool enabled = map.TryGetValue(id, out var val) && val;
            Applications.Add(new AppIntegrationItemViewModel(id, name, detail, enabled, Save));
        }
    }

    private void Save()
    {
        _config.Update(cfg =>
        {
            cfg.AppIntegrations ??= new();
            foreach (var app in Applications)
            {
                cfg.AppIntegrations[app.Id] = app.IsEnabled;
            }
        });
        SettingsChanged?.Invoke();
    }

    [RelayCommand]
    public void EnableAll()
    {
        foreach (var app in Applications)
        {
            app.IsEnabled = true;
        }
    }

    [RelayCommand]
    public void DisableAll()
    {
        foreach (var app in Applications)
        {
            app.IsEnabled = false;
        }
    }
}

public partial class AboutViewModel : ObservableObject
{
    private readonly ConfigService? _config;
    private readonly Func<WindowsDiagnosticSnapshot>? _diagnosticSnapshotProvider;
    private readonly Action<string> _clipboardWriter;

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

    [ObservableProperty]
    private string _architecture = Environment.Is64BitProcess ? "x64 (64位)" : "x86 (32位)";

    [ObservableProperty]
    private string _logDirectoryPath;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDiagnosticCopyStatus))]
    private string _diagnosticCopyStatus = string.Empty;

    [ObservableProperty]
    private string _diagnosticCopyStatusColor = "#44FF88";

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
        Action<string>? clipboardWriter = null)
    {
        _config = config;
        _fetchRelease = fetchRelease;
        _diagnosticSnapshotProvider = diagnosticSnapshotProvider;
        _clipboardWriter = clipboardWriter ?? WriteTextToClipboard;
        _receiveUpdateNotifications = _config?.Current.ReceiveUpdateNotifications ?? true;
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
            DiagnosticCopyStatusColor = "#44FF88";
            DiagnosticCopyStatus = "✓ 已复制诊断信息到剪贴板，可直接粘贴发送反馈。";
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to copy diagnostic summary to clipboard: {ex.Message}", "AboutViewModel");
            DiagnosticCopyStatusColor = "#FF6666";
            DiagnosticCopyStatus = $"复制诊断信息失败：{ex.Message}";
        }
    }

    private WindowsDiagnosticSnapshot CreateFallbackDiagnosticSnapshot()
    {
        string logPath = AppLogger.CurrentLogFilePath;
        bool logExists = System.IO.File.Exists(logPath);
        long? logSize = logExists ? new System.IO.FileInfo(logPath).Length : null;
        var input = _config?.Current.InputTool;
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
            EtwCaptureStatus: "unknown",
            VoiceTool: input?.Tool.ToString() ?? "unselected",
            VoiceTriggerMode: input?.TriggerMode.ToString() ?? "unknown",
            VoiceShortcutName: string.IsNullOrWhiteSpace(input?.Shortcut) ? "unknown" : input.Shortcut,
            PreferredAudioInput: string.IsNullOrWhiteSpace(input?.PreferredAudioInputDevice) ? "default" : input.PreferredAudioInputDevice,
            RuntimeLogEnabled: DiagnosticLoggingEnabled,
            RuntimeLogAvailable: logExists,
            RuntimeLogPath: logPath,
            RuntimeLogSizeBytes: logSize);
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
        throw lastError ?? new InvalidOperationException("无法访问系统剪贴板");
    }

    [RelayCommand]
    public void OpenWebsite() => AppLinks.OpenExternalUrl(AppLinks.WebsiteUrl);

    [RelayCommand]
    public void OpenGitHub() => AppLinks.OpenExternalUrl(AppLinks.GitHubUrl);

    [RelayCommand]
    public void OpenUrl(string? url) => AppLinks.OpenExternalUrl(url);
}
