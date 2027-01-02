// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Integrations;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;
using RemoteBuddy.Core.Remotes;
using RemoteBuddy.Platform.Windows.Bluetooth;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.ViewModels;

public partial class MainViewModel : ObservableObject, IDisposable
{
    private record struct ActiveVoiceSession(
        ulong DeviceAddress,
        long Token,
        VoiceTriggerMode TriggerMode,
        string Shortcut,
        TargetInputTool Tool,
        bool UsesUsbIp,
        Action? ReleaseAudio,
        bool IsAppNative = false,
        string? AppNativeEntryId = null,
        string? AppNativeName = null,
        nint PinnedWindow = 0,
        uint PinnedProcessId = 0,
        bool ShortcutSent = false,
        IUsbKeyboardSender? Keyboard = null);

    private readonly ConfigService _configService;
    private readonly IBluetoothManager _bluetoothManager;
    private readonly RawInputReceiver _rawInputReceiver = new();
    private readonly Dictionary<ulong, HidDeviceReader> _hidReaders = new();
    private readonly Dictionary<ulong, long> _hidReaderGenerations = new();
    private readonly HashSet<ulong> _hidReaderLookupsInFlight = [];
    private readonly object _deviceArrivalLock = new();
    private readonly HashSet<IntPtr> _pendingDeviceArrivals = [];
    private CancellationTokenSource? _deviceArrivalDebounceCts;
    internal const long SystemResumeCoalesceWindowMs = 2000;
    private const int DeviceArrivalDebounceMs = 60;
    private long _lastSystemResumeTickMs = long.MinValue / 2;
    // Only the desktop host inspects live foreground windows; headless tests inject a fake IAppComposerFocus.
    internal IAppComposerFocus AppComposerFocusForTest { get; set; } =
        System.Windows.Application.Current is App ? new AppComposerFocus() : NoOpAppComposerFocus.Instance;
    private CancellationTokenSource? _pendingAppFocus;
    private readonly UsbKeyboardDriverViewModel _usbKeyboardDriver;
    private readonly SemaphoreSlim _usbIpCustomShortcutGate = new(1, 1);
    private readonly SemaphoreSlim _usbIpKeyboardIoGate = new(1, 1);
    private Task _pendingUsbIpShortcutTask = Task.CompletedTask;
    private Task _pendingVoiceShortcutTask = Task.CompletedTask;
    private Task _pendingVoiceEndTask = Task.CompletedTask;
    private long _shortcutSequenceGeneration;
    private long _pendingShortcutSequenceAddress;
    private Action? _cancelPendingShortcutSequence;
    private volatile bool _disposed;
    private readonly object _voiceLifecycleLock = new();
    private ActiveVoiceSession? _activeVoiceSession;
    private long _voiceEventSeq;
    private ulong _liveVoiceAddress;
    private long _liveVoiceToken;

    internal Task PendingUsbIpShortcutTaskForTest => _pendingUsbIpShortcutTask;
    internal Task PendingVoiceShortcutTaskForTest => _pendingVoiceShortcutTask;
    internal Task PendingVoiceEndTaskForTest => _pendingVoiceEndTask;

    private void SetActiveVoiceSession(ActiveVoiceSession? session)
    {
        lock (_voiceLifecycleLock)
        {
            _activeVoiceSession = session;
        }
    }

    internal Func<bool> IsAdministratorForTest { get; set; } = BluetoothAdapterHelper.IsAdministrator;
    internal Func<string, bool> SendShortcutClickForTest { get; set; } = NativeInputSender.SendShortcutClick;
    internal Func<string, bool> SendVoiceShortcutDownForTest { get; set; } = NativeInputSender.SendShortcutDown;
    internal Func<string, bool> SendVoiceShortcutUpForTest { get; set; } = NativeInputSender.SendShortcutUp;
    internal Func<string, bool> SendVoiceShortcutClickForTest { get; set; } = NativeInputSender.SendShortcutClick;
    internal Func<MediaCommand, bool> SendMediaForTest { get; set; } = NativeInputSender.SendMedia;
    internal Func<string?, Action<string>?, bool> OpenUrlForTest { get; set; } = WindowsApplicationLauncher.OpenUrl;
    internal Func<ushort, bool, bool> SendDirectPassthroughKeyForTest { get; set; } = NativeInputSender.SendKey;
    internal Func<bool> RestartAsAdministratorForTest { get; set; } = BluetoothAdapterHelper.RestartAppAsAdministrator;
    internal Func<Guid, bool> ResumeOnboardingAsAdministrator { get; set; } = id => BluetoothAdapterHelper.RestartAppAsAdministrator(id);
    internal ActionFeedbackCenter ActionFeedbackCenter { get; }
    internal IUsbKeyboardSender? UsbKeyboardForTest
    {
        get => _usbKeyboardDriver.ReadyKeyboard;
        set => _usbKeyboardDriver.SetKeyboardForTest(value);
    }

    internal enum InputSource { Direct, RawInput, HidReader, Gatt, WudfTap }

    private readonly Dictionary<ulong, RemoteButtonGestures> _gestures = new();
    private readonly Dictionary<ulong, Dictionary<(RemoteButton Button, bool Down), (long Time, InputSource Source)>> _dedup = new();
    private readonly Dictionary<(ulong Address, RemoteButton Button), bool> _buttonLogicalDown = new();
    private readonly Dictionary<(ulong Address, RemoteButton Button), InputSource> _activePressSource = new();
    internal Func<long> GetTickCount64ForTest { get; set; } = static () => Environment.TickCount64;
    internal Func<int, Action, Action> ScheduleButtonGestureForTest { get; set; } = ScheduleButtonGesture;
    internal Func<int, Action, Action> ScheduleShortcutSequenceForTest { get; set; } = ScheduleButtonGesture;
    private readonly CommonPhraseStore _commonPhraseStore;
    private readonly CommonPhraseRouting _commonPhraseRouting = new();
    private bool _isCommonPhraseOverlayOpen;
    private CommonPhraseTarget? _commonPhraseTarget;
    private sealed record WheelSession(ulong Address, string DeviceId, RemoteModelType Model,
        IReadOnlyDictionary<RemoteButton, ConfiguredButtonAction> Actions);
    private WheelSession? _wheelSession;
    internal ICommonPhraseInserter CommonPhraseInserterForTest { get; set; } = new WindowsCommonPhraseInserter();
    internal nint CommonPhraseTargetWindowHandle => _commonPhraseTarget?.WindowHandle ?? 0;
    private readonly HashSet<ulong> _readyAddresses = new();
    private readonly Dictionary<IntPtr, ulong> _rawAddresses = new();
    private readonly HashSet<IntPtr> _nonTargetRawHandles = new();
    private readonly HashSet<(ulong Address, InputSource Source, string Outcome)> _loggedButtonRoutes = [];
    // Key-mapping diagnostics are deduplicated by the full resolution signature
    // so repeated presses of the same button in the same app do not flood the log.
    private readonly HashSet<(ulong Address, RemoteButton Button, string Signature)> _loggedMappingResolutions = [];
    private readonly Action<ConfiguredButtonAction>? _executeMappingOverride;
    internal Func<ForegroundApplication?> CaptureForegroundApplicationForTest { get; set; } = ForegroundApplication.Capture;

    internal void SimulateRealtimeHidSourceExitForTest(ulong address, InputSource source)
    {
        ClearObservedButtonSources(address, source);
        ResetDeviceGestures(address);
    }

    private void CancelActiveGestures()
    {
        CancelPendingShortcutSequence();
        StopAllDirectPassthrough();
        foreach (var gestures in _gestures.Values) gestures.Reset();
    }

    private void ResetGestures()
    {
        // A later key-up can be ignored once the logical down state is cleared.
        CancelActiveGestures();
        _gestures.Clear();
        _dedup.Clear();
        _buttonLogicalDown.Clear();
        _activePressSource.Clear();
    }

    private void CancelButtonPressForSource(ulong address, RemoteButton button, InputSource expectedSource)
    {
        // A forced release is cancellation, not a short tap. Do not commit a
        // pending click or cancel a press that belongs to another source.
        bool hadOwner = _activePressSource.TryGetValue((address, button), out var owner);
        if (hadOwner && owner != expectedSource)
            return;
        if (_gestures.TryGetValue(address, out var gestures))
            gestures.CancelButton(button);
        StopDirectPassthrough(address, button);
        _activePressSource.Remove((address, button));
        _buttonLogicalDown.Remove((address, button));
        _commonPhraseRouting.CancelHeldButton(button, GetPhraseRoutingSource(address));
        var sourceDevice = KnownRemotes().FirstOrDefault(device => device.BluetoothAddress == address);
        if (button == RemoteButton.Voice && hadOwner && sourceDevice != null)
        {
            StopHoldToTalkVoiceSessionOnForcedRelease(sourceDevice);
        }
        if (ActiveOnboardingVm == null && sourceDevice != null)
        {
            ShowMappingPress(button, false, sourceDevice);
        }
    }

    internal void CancelActivePressesForSources(ulong address, params InputSource[] sources)
    {
        if (sources.Length == 0) return;
        var ownedButtons = _activePressSource
            .Where(pair => pair.Key.Address == address && Array.IndexOf(sources, pair.Value) >= 0)
            .Select(pair => (pair.Key.Button, Source: pair.Value))
            .ToArray();
        foreach (var (button, source) in ownedButtons)
        {
            CancelButtonPressForSource(address, button, source);
        }
    }

    private void ResetDeviceGestures(ulong address)
    {
        CancelPendingShortcutSequence(address);
        StopDirectPassthroughForDevice(address);
        if (_gestures.Remove(address, out var gestures)) gestures.Reset();
        _dedup.Remove(address);
        foreach (var key in _buttonLogicalDown.Keys.Where(k => k.Address == address).ToArray())
            _buttonLogicalDown.Remove(key);
        foreach (var key in _activePressSource.Keys.Where(k => k.Address == address).ToArray())
            _activePressSource.Remove(key);
        string phraseSource = GetPhraseRoutingSource(address);
        if (string.Equals(_commonPhraseRouting.Owner, phraseSource, StringComparison.Ordinal))
        {
            CloseAllOverlays();
        }
        _commonPhraseRouting.Reset(phraseSource);
    }

    private static string GetPhraseRoutingSource(ulong address) => $"hid:{address:X12}";

    [ObservableProperty]
    private string _currentTitle = AppLocalization.Get("About_AppName");

    [ObservableProperty]
    private string _activePageName = "General";

    public string SidebarActiveSection => ActivePageName == "CommonPhrases" ? "Mapping" : ActivePageName;

    [ObservableProperty]
    private bool _isConnected = false;

    [ObservableProperty]
    private string _connectedDeviceName = AppLocalization.Get("Sidebar_NoDevice");

    [ObservableProperty]
    private string _sidebarConnectionDotColor = "#888888";

    [ObservableProperty]
    private float _currentAudioLevel = 0f;

    [ObservableProperty]
    private bool _isVoiceActive = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarningBanner))]
    private string _warningBannerMessage = string.Empty;

    [ObservableProperty]
    private string _warningBannerActionText = string.Empty;

    public bool HasWarningBanner => !string.IsNullOrEmpty(WarningBannerMessage);
    public bool HasConfigReadBlocked => _configService.IsReadBlocked && !_configService.IsReadOnlyDueToFutureVersion;
    public bool HasSettingsSaveFailure => _configService.HasSaveFailure && !_configService.IsReadOnlyDueToFutureVersion && !_configService.IsReadBlocked;
    public bool HasFutureVersionConfig => _configService.IsReadOnlyDueToFutureVersion;

    private enum WarningKind { None, Audio, UsbKeyboard, AdminRequired }
    private WarningKind _activeWarningKind;
    private string? _activeWarningAudioReason;
    private string? _activeWarningUsbMessageKey;
    private string? _activeWarningUsbRecoveryKey;

    public GeneralViewModel GeneralVm { get; }
    public DevicesViewModel DevicesVm { get; }
    public MappingViewModel MappingVm { get; }
    public CommonPhrasesViewModel CommonPhrasesVm { get; }
    public IntegrationsViewModel IntegrationsVm { get; }
    public EnvironmentViewModel EnvironmentVm { get; }
    public AppIntegrationViewModel AppIntegrationVm { get; }
    public AboutViewModel AboutVm { get; }
    public SettingsViewModel SettingsVm { get; }
    internal CommonPhraseStore CommonPhraseStore => _commonPhraseStore;

    private OnboardingViewModel? _activeOnboardingVm;
    public OnboardingViewModel? ActiveOnboardingVm
    {
        get => _activeOnboardingVm;
        set
        {
            if (ReferenceEquals(_activeOnboardingVm, value)) return;
            CancelPendingAppFocus();
            bool leavingVoiceOnboarding = _activeOnboardingVm is { Mode: not WizardMode.DeviceOnly };
            if (_activeOnboardingVm != null)
            {
                _activeOnboardingVm.UsbKeyboardDriver = null;
                _activeOnboardingVm.EnvironmentVm = null;
                _activeOnboardingVm.IsAdministratorCheck = BluetoothAdapterHelper.IsAdministrator;
                _activeOnboardingVm.RestartAsAdministratorRequested = null;
                _activeOnboardingVm.PropertyChanged -= OnOnboardingPropertyChanged;
            }
            _activeOnboardingVm = value;
            bool enteringVoiceOnboarding = _activeOnboardingVm is { Mode: not WizardMode.DeviceOnly };
            if (_activeOnboardingVm != null)
            {
                _activeOnboardingVm.UsbKeyboardDriver = _usbKeyboardDriver;
                _activeOnboardingVm.EnvironmentVm = EnvironmentVm;
                _activeOnboardingVm.IsAdministratorCheck = () => IsAdministratorForTest();
                _activeOnboardingVm.RestartAsAdministratorRequested = RestartAsAdministrator;
                _activeOnboardingVm.NotifyAdminStatusChanged();
                _activeOnboardingVm.PropertyChanged += OnOnboardingPropertyChanged;
            }
            if (leavingVoiceOnboarding || enteringVoiceOnboarding)
            {
                CancelPendingVoiceModeChange();
            }
            ResetGestures();
            RefreshInputSources();
            if (value == null)
            {
                ApplyPendingVoiceInputModeChange();
                ReconnectDeferredProbeDevicesAfterOnboarding();
            }
            IntegrationsVm.RefreshBusyState();
        }
    }

    private InputToolConfig GetEffectiveInputToolConfig()
    {
        var saved = _configService.Current.InputTool;
        if (ActiveOnboardingVm is { } onboarding) return onboarding.ActiveVerificationInputTool ?? saved;
        return saved;
    }

    private void OnOnboardingPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(OnboardingViewModel.SelectedDevice) or nameof(OnboardingViewModel.IsDeviceConnected) ||
                 (args.PropertyName == nameof(OnboardingViewModel.CurrentStep) && ActiveOnboardingVm?.CurrentWizardStep == WizardStep.ButtonTest))
        {
            RefreshInputSources();
        }
    }

    private void OnMappingsChanged()
    {
        ResetGestures();
        IntegrationsVm.RefreshVoiceModeShortcuts();
    }

    internal void ShowVoiceShortcutStartupNotice()
    {
        if (IsAdministratorForTest() || HasWarningBanner)
            return;

        _activeWarningKind = WarningKind.UsbKeyboard;
        _activeWarningUsbMessageKey = "Warning_UsbKeyboardAdmin";
        _activeWarningUsbRecoveryKey = "Warning_Action_RestartAdmin";
        ApplyActiveWarningLocalization();
    }

    private volatile bool _isMainWindowOpen;

    public bool IsMainWindowOpen
    {
        get => _isMainWindowOpen;
        set
        {
            _isMainWindowOpen = value;
            if (!value && CurrentAudioLevel != 0f)
            {
                RunOnUi(() => CurrentAudioLevel = 0f);
            }
        }
    }

    private bool _isMainWindowActive;
    public bool IsMainWindowActive
    {
        get => _isMainWindowActive;
        set
        {
            if (_isMainWindowActive == value) return;
            _isMainWindowActive = value;
            if (value && IsMappingPreviewSuppressed()) CancelActiveGestures();
        }
    }

    private bool _isModalConfirmationOpen;
    public bool IsModalConfirmationOpen
    {
        get => _isModalConfirmationOpen;
        set
        {
            if (_isModalConfirmationOpen == value) return;
            _isModalConfirmationOpen = value;
            if (value) CancelActiveGestures();
        }
    }

    internal bool IsMappingPreviewSuppressed() =>
        ActiveOnboardingVm == null &&
        (IsModalConfirmationOpen || (IsMainWindowActive && ActivePageName == "Mapping"));

    public event Action<WizardMode>? RequestOpenWizard;
    public event Action<WizardMode, int?>? RequestOpenWizardWithMode;
    public event Action<object?>? RequestOpenNewRemoteProbe;
    public event Action<RemoteModelType?, CommonPhraseStore>? RequestToggleCommonPhraseOverlay;
    public event Action? RequestCloseCommonPhraseOverlay;
    public event Action<RemoteModelType?, IReadOnlyDictionary<RemoteButton, string>>? RequestToggleShortcutWheelOverlay;
    public event Action? RequestCloseShortcutWheelOverlay;
    public event Action? RequestActivateMainWindow;

    public MainViewModel(ConfigService configService, IBluetoothManager bluetoothManager)
        : this(configService, bluetoothManager, null) { }

    internal MainViewModel(ConfigService configService, IBluetoothManager bluetoothManager, Action<ConfiguredButtonAction>? executeMapping,
        Func<IUsbKeyboardSender?>? loadUsbKeyboard = null, Func<bool>? isAdministrator = null,
        Func<IUsbKeyboardSender, bool>? activateUsbKeyboard = null,
        Func<Services.WindowsRelease, IProgress<double>, CancellationToken, Task>? applyUpdate = null)
    {
        if (isAdministrator != null) IsAdministratorForTest = isAdministrator;
        _executeMappingOverride = executeMapping;
        _configService = configService;
        _bluetoothManager = bluetoothManager;
        ActionFeedbackCenter = new ActionFeedbackCenter(
            hideAllFeedback: () => _configService.Current.HideAllActionFeedback,
            hideSuccessFeedback: () => _configService.Current.HideSuccessActionFeedback);
        _commonPhraseStore = new CommonPhraseStore(
            CommonPhraseStore.ResolveDefaultPathForConfigDirectory(_configService.ConfigFilePath));
        _rawInputReceiver.PhysicalVoiceKeyStateChanged += OnRawVoiceKeyStateChanged;

        GeneralVm = new GeneralViewModel(_configService, _bluetoothManager, mode => RequestOpenWizard?.Invoke(mode), Navigate);
        DevicesVm = new DevicesViewModel(
            _configService,
            _bluetoothManager,
            mode => RequestOpenWizard?.Invoke(mode),
            openNewRemoteProbe: () => RequestOpenNewRemoteProbe?.Invoke(null));
        MappingVm = new MappingViewModel(_configService, mode => RequestOpenWizard?.Invoke(mode), Navigate, () => IsAdministratorForTest());
        CommonPhrasesVm = new CommonPhrasesViewModel(
            _commonPhraseStore,
            () => MappingVm.SelectedDevice?.ModelType,
            () => Navigate("Mapping"),
            () => MappingVm.SelectedDevice);
        DevicesVm.DevicesChanged += OnDevicesChanged;
        MappingVm.MappingsChanged += OnMappingsChanged;
        _usbKeyboardDriver = new UsbKeyboardDriverViewModel(
            () => IsAdministratorForTest(), FinishUsbKeyboardVoiceSession, loadUsbKeyboard,
            activateUsbKeyboard, restartAsAdministrator: RestartAsAdministrator);
        CommonPhraseInserterForTest = new WindowsCommonPhraseInserter(() => SendShortcutClickUnifiedSync("Ctrl+V", out _));
        IntegrationsVm = new IntegrationsViewModel(
            _configService,
            mode => RequestOpenWizard?.Invoke(mode),
            getUsbKeyboardDriver: () => _usbKeyboardDriver,
            navigate: Navigate,
            openIntegrationWizard: index => RequestOpenWizardWithMode?.Invoke(WizardMode.Integration, index),
            activateVoiceMode: index => SwitchVoiceInputMode(index),
            deleteVoiceMode: index => DeleteVoiceInputMode(index),
            renameVoiceMode: (index, name) => RenameVoiceInputMode(index, name),
            isVoiceBusy: () => IsVoiceConfigurationBusy,
            getSelectedDevice: () => MappingVm.SelectedDevice);
        EnvironmentVm = new EnvironmentViewModel(() => IsAdministratorForTest())
        {
            UsbKeyboardDriver = _usbKeyboardDriver,
            RestartApplicationAsAdministrator = RestartAsAdministrator,
            RetryFailedButtonCapture = RefreshInputSources,
            RecoverAfterBluetoothRestartAsync = RecoverAfterBluetoothRestartAsync
        };
        GeneralVm.ObservePermissionDetails(EnvironmentVm);
        AppIntegrationVm = new AppIntegrationViewModel(
            _configService,
            captureService: null,
            testFocusHandler: (entry, ct) => AppComposerFocusForTest.TestFocusCustomIntegrationAsync(entry, ct));
        AppIntegrationVm.SettingsChanged += OnAppIntegrationSettingsChanged;
        AboutVm = new AboutViewModel(
            _configService,
            Services.WindowsRelease.FetchAsync,
            BuildDiagnosticSnapshot,
            openNewRemoteProbe: () => RequestOpenNewRemoteProbe?.Invoke(null),
            applyUpdate: applyUpdate);
        SettingsVm = new SettingsViewModel(_configService, mode => RequestOpenWizard?.Invoke(mode));
        GeneralVm.PreferencesChanged += OnGeneralPreferencesChanged;
        SettingsVm.PreferencesChanged += OnSettingsPreferencesChanged;
        AboutVm.PreferencesChanged += OnAboutPreferencesChanged;

        _rawInputReceiver.DeviceFilter = IsTargetDevice;
        _rawInputReceiver.DeviceModelResolver = ResolveRawModelType;

        _bluetoothManager.ConnectionStatusChanged += OnConnectionStatusChanged;
        _bluetoothManager.ConnectionDisplayStateChanged += OnConnectionDisplayStateChanged;
        _bluetoothManager.AudioLevelChanged += OnAudioLevelChanged;
        _bluetoothManager.VoiceSessionStarted += OnVoiceSessionStarted;
        _bluetoothManager.VoiceSessionEnded += OnVoiceSessionEnded;
        _bluetoothManager.VoiceButtonPressed += OnVoiceButtonPressed;
        _bluetoothManager.AudioOutputFailed += OnAudioOutputFailed;
        _bluetoothManager.VoiceAudioInactivityTimedOut += OnVoiceAudioInactivityTimedOut;
        _bluetoothManager.GattButtonEvent += OnGattButtonEvent;
        _rawInputReceiver.ButtonEvent += OnRawButtonEvent;
        _configService.SaveFailureChanged += OnSettingsSaveFailureChanged;
        AppLocalization.LanguageChanged += OnAppLocalizationChanged;
        UpdateConnectedDeviceName(_bluetoothManager.IsConnected, _bluetoothManager.ConnectedDeviceName);
    }

    private void OnAppLocalizationChanged() => RunOnUi(RefreshLocalization);

    internal void RefreshLocalization()
    {
        CurrentTitle = AppLocalization.Get("About_AppName");
        UpdateConnectedDeviceName(false, string.Empty);
        if (_activeWarningKind != WarningKind.None)
        {
            ApplyActiveWarningLocalization();
        }

        GeneralVm.RefreshLocalization();
        DevicesVm.RefreshLocalization();
        MappingVm.RefreshLocalization();
        CommonPhrasesVm.RefreshLocalization();
        IntegrationsVm.RefreshLocalization();
        EnvironmentVm.RefreshLocalization();
        AppIntegrationVm.RefreshLocalization();
        AboutVm.RefreshLocalization();
        SettingsVm.RefreshLocalization();
        _usbKeyboardDriver.RefreshLocalization();
    }

    private void ApplyActiveWarningLocalization()
    {
        switch (_activeWarningKind)
        {
            case WarningKind.UsbKeyboard:
                WarningBannerMessage = AppLocalization.Get(_activeWarningUsbMessageKey ?? "Warning_UsbKeyboardAdmin");
                WarningBannerActionText = AppLocalization.Get(_activeWarningUsbRecoveryKey ?? "Warning_Action_RestartAdmin");
                break;
            case WarningKind.Audio:
                WarningBannerMessage = string.IsNullOrWhiteSpace(_activeWarningAudioReason)
                    ? AppLocalization.Get("Warning_AudioOutput_NotReady")
                    : AppLocalization.Format("Warning_AudioOutput_Failed", _activeWarningAudioReason);
                WarningBannerActionText = AppLocalization.Get("Warning_Action_ViewDriver");
                break;
            case WarningKind.AdminRequired:
                WarningBannerMessage = AppLocalization.Get("Warning_AdminRequired");
                WarningBannerActionText = AppLocalization.Get("Warning_Action_RestartAdmin");
                break;
        }
    }

    private void OnSettingsSaveFailureChanged() => RunOnUi(() =>
    {
        OnPropertyChanged(nameof(HasConfigReadBlocked));
        OnPropertyChanged(nameof(HasSettingsSaveFailure));
        OnPropertyChanged(nameof(HasFutureVersionConfig));
    });

    [RelayCommand]
    private void ReloadConfig()
    {
        _configService.Load();
        OnPropertyChanged(nameof(HasConfigReadBlocked));
        OnPropertyChanged(nameof(HasSettingsSaveFailure));
        OnPropertyChanged(nameof(HasFutureVersionConfig));
        if (_configService.IsReadBlocked)
        {
            return;
        }

        GeneralVm.SyncFromConfig();
        SettingsVm.SyncFromConfig();
        AboutVm.SyncFromConfig();
        DevicesVm.Reload();
        MappingVm.SyncWithDevices();
        IntegrationsVm.Reload();
        AppIntegrationVm.LoadIntegrations();
        _bluetoothManager.SetAutoReconnectTargets(_configService.Current.Devices.Select(d => d.BluetoothAddress));
        RefreshInputSources();
        RefreshConnectedDeviceName();
        GeneralVm.RefreshRemoteStatus();
        SyncActionFeedbackVisibility();
    }

    [RelayCommand]
    private void RetrySettingsSave()
    {
        if (_configService.IsReadBlocked)
        {
            ReloadConfig();
            return;
        }
        _configService.Save();
    }

    private void OnDevicesChanged()
    {
        _bluetoothManager.SetAutoReconnectTargets(_configService.Current.Devices.Select(d => d.BluetoothAddress));
        MappingVm.SyncWithDevices();
        IntegrationsVm.RefreshVoiceModeShortcuts();
        RefreshInputSources();
        RefreshConnectedDeviceName();
        GeneralVm.RefreshRemoteStatus();
    }

    internal void RefreshConnectedDeviceName() =>
        UpdateConnectedDeviceName(_bluetoothManager.IsConnected, _bluetoothManager.ConnectedDeviceName);

    private void OnAudioOutputFailed(ulong address, string reason) => RunOnUi(() =>
    {
        _activeWarningKind = WarningKind.Audio;
        _activeWarningAudioReason = reason;
        ApplyActiveWarningLocalization();
        EnvironmentVm.RefreshStatus();
    });

    private void OnVoiceAudioInactivityTimedOut(ulong address) => RunOnUi(() =>
    {
        if (_disposed) return;
        ActionFeedbackCenter.RecordFailure(
            actionId: "voice_audio_timeout",
            actionName: AppLocalization.Get("Feedback_VoiceInput"),
            reason: AppLocalization.Get("Feedback_Voice_AudioInactivityTimeout"));
    });

    [RelayCommand]
    public void DismissWarningBanner()
    {
        _activeWarningKind = WarningKind.None;
        WarningBannerMessage = string.Empty;
        WarningBannerActionText = string.Empty;
    }

    [RelayCommand]
    public void ExecuteWarningBannerAction()
    {
        switch (_activeWarningKind)
        {
            case WarningKind.UsbKeyboard:
                if (IsAdministratorForTest()) Navigate("Permissions");
                else RestartAsAdministrator();
                break;
            case WarningKind.Audio:
                Navigate("Permissions");
                break;
            case WarningKind.AdminRequired:
                RestartAsAdministrator();
                break;
        }
    }

    private void RestartAsAdministrator()
    {
        var onboarding = ActiveOnboardingVm;
        bool restarted = onboarding is { CurrentWizardStep: WizardStep.DriverCheck or WizardStep.DeviceConnect or WizardStep.ButtonTest } ||
                         onboarding is { UsesUsbKeyboard: true, CurrentWizardStep: WizardStep.ImeConfig or WizardStep.TranscriptionVerify }
            ? RestartOnboardingAsAdministrator(onboarding)
            : RestartAsAdministratorForTest();
        if (!restarted) return;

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

    private bool RestartOnboardingAsAdministrator(OnboardingViewModel onboarding)
    {
        Guid resumeId = Guid.NewGuid();
        var draft = onboarding.CreateElevationDraft();
        if (!draft.TrySave(_configService.ConfigFilePath, resumeId))
        {
            onboarding.ValidationError = AppLocalization.Get("Onboarding_Err_SaveElevationDraft");
            return false;
        }

        if (ResumeOnboardingAsAdministrator(resumeId)) return true;
        OnboardingElevationDraft.Delete(_configService.ConfigFilePath, resumeId);
        return false;
    }

    private IEnumerable<RemoteDevice> KnownRemotes()
    {
        if (ActiveOnboardingVm?.SelectedDevice is { BluetoothAddress: not 0 } onboarding)
            yield return onboarding;
        foreach (var device in _configService.Current.Devices)
            if (device.BluetoothAddress != 0)
                yield return device;
    }

    private (RemoteModelType ModelType, IRemoteDefinition Definition) ResolveEffectiveRemote(RemoteDevice device)
    {
        var effectiveModel = device.ModelType != RemoteModelType.Unknown
            ? device.ModelType
            : RemoteCatalog.DetectModelTypeByName(device.Name);
        // Refine by DIS model number (2A24): ZTKA-IR57 shares VID/PID 18D1:9451
        // with GY3LE but uses a compact key protocol and 8 kHz in-band-header audio.
        // MultiRemoteBluetoothManager.ConnectedDeviceInformation only describes
        // the current device; DIS refinement must use this device's own info.
        var readyInfo = _bluetoothManager.IsDeviceReady(device.BluetoothAddress)
            ? _bluetoothManager.GetDeviceInformation(device.BluetoothAddress)
            : null;
        if (RemoteCatalog.RefineModelTypeFromHardware(effectiveModel, readyInfo) is { } refinedModel)
        {
            effectiveModel = refinedModel;
        }
        return (effectiveModel, RemoteCatalog.Get(effectiveModel));
    }

    internal int BluetoothRestartReconnectDelayMs { get; set; } = 250;

    internal async Task RecoverAfterBluetoothRestartAsync()
    {
        if (_disposed) return;

        var knownByAddress = KnownRemotes()
            .Where(d => d.BluetoothAddress != 0)
            .GroupBy(d => d.BluetoothAddress)
            .ToDictionary(g => g.Key, g => g.First());

        ulong[] readyAddresses = knownByAddress.Keys
            .Where(addr => _bluetoothManager.IsDeviceReady(addr))
            .Concat(_bluetoothManager.ConnectedDeviceAddresses.Where(addr => addr != 0))
            .Distinct()
            .ToArray();

        // Intentionally resets auto-reconnect backoff/cooldown and schedules a resume sweep
        // so remotes that disconnected during the adapter cycle reconnect automatically.
        // Any overlap with the explicit ConnectAsync calls below is deduplicated by
        // BluetoothAutoReconnectCoordinator's InFlightConnect guard.
        _bluetoothManager.NotifySystemResume();

        if (readyAddresses.Length > 0)
        {
            AppLogger.Info(
                $"Reconnecting {readyAddresses.Length} remote(s) after Bluetooth adapter restart to rebuild GATT/ATVV sessions: {string.Join(",", readyAddresses.Select(a => $"0x{a:X12}"))}",
                "MainViewModel");
            foreach (ulong address in readyAddresses)
            {
                _bluetoothManager.DisconnectDevice(address);
            }

            if (BluetoothRestartReconnectDelayMs > 0)
                await Task.Delay(BluetoothRestartReconnectDelayMs).ConfigureAwait(false);
            if (_disposed) return;

            // OnConnectionStatusChanged + RefreshInputSources reconcile Devices UI state and
            // input sources after reconnection; Devices-page inline error feedback is
            // intentionally not mutated by this background recovery path.
            await Task.WhenAll(readyAddresses.Select(async address =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    if (knownByAddress.TryGetValue(address, out var device))
                    {
                        _bluetoothManager.SetDeviceVoiceSettings(device);
                    }
                    bool ok = await _bluetoothManager.ConnectAsync(address).ConfigureAwait(false);
                    if (ok)
                        AppLogger.Info($"Post-adapter-restart reconnect succeeded for 0x{address:X12} ({sw.ElapsedMilliseconds}ms)", "MainViewModel");
                    else
                        AppLogger.Warn($"Post-adapter-restart reconnect returned false for 0x{address:X12} ({sw.ElapsedMilliseconds}ms)", "MainViewModel");
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"Post-adapter-restart reconnect failed for 0x{address:X12} ({sw.ElapsedMilliseconds}ms): {ex.Message}", "MainViewModel");
                }
            })).ConfigureAwait(false);
            if (_disposed) return;
        }

        RunOnUi(RefreshInputSources);
    }

    internal void RefreshInputSources()
    {
        if (_isNewRemoteProbeActive) return;
        _nonTargetRawHandles.Clear();

        var devices = KnownRemotes().DistinctBy(device => device.BluetoothAddress).ToArray();
        var ready = devices.Where(device => _bluetoothManager.IsDeviceReady(device.BluetoothAddress)).ToArray();
        SyncWudfTapReceivers(ready);

        var addresses = ready.Select(device => device.BluetoothAddress).ToHashSet();
        foreach (ulong address in _readyAddresses.Except(addresses).ToArray())
        {
            _loggedButtonRoutes.RemoveWhere(entry => entry.Address == address);
            _loggedMappingResolutions.RemoveWhere(entry => entry.Address == address);
            ClearObservedButtonSources(address);
            ResetDeviceGestures(address);
            foreach (var handle in _rawAddresses.Where(pair => pair.Value == address).Select(pair => pair.Key).ToArray())
            {
                _rawInputReceiver.ResetDeviceState(handle);
                _rawAddresses.Remove(handle);
            }
            BumpHidReaderGeneration(address);
            if (_hidReaders.Remove(address, out var reader)) reader.Dispose();
        }

        foreach (var device in ready)
        {
            ulong address = device.BluetoothAddress;
            if (!_readyAddresses.Contains(address)) LogRemoteShortcutConfiguration(device);
            EnsureHidReader(device);
        }

        _readyAddresses.Clear();
        _readyAddresses.UnionWith(addresses);
    }

    private void BumpHidReaderGeneration(ulong address)
    {
        _hidReaderGenerations[address] = _hidReaderGenerations.GetValueOrDefault(address) + 1;
        _hidReaderLookupsInFlight.Remove(address);
    }

    private void EnsureHidReader(RemoteDevice device, string? verifiedArrivalPath = null)
    {
        ulong address = device.BluetoothAddress;
        if (_hidReaders.TryGetValue(address, out var existing))
        {
            if (existing.IsRunning) return;
            RemoveHidReader(address, existing);
        }

        if (System.Windows.Application.Current?.Dispatcher == null)
        {
            var syncInfo = HidDeviceReader.FindBestDevice(address);
            if (syncInfo == null && verifiedArrivalPath != null)
                syncInfo = HidDeviceReader.QueryDeviceInfo(verifiedArrivalPath);
            StartHidReaderWithInfo(device, syncInfo);
            return;
        }

        if (!_hidReaderLookupsInFlight.Add(address))
            return;

        long generation = _hidReaderGenerations.GetValueOrDefault(address);
        _ = Task.Run(() =>
        {
            HidDeviceInfo? info = null;
            try
            {
                info = HidDeviceReader.FindBestDevice(address);
                if (info == null && verifiedArrivalPath != null)
                    info = HidDeviceReader.QueryDeviceInfo(verifiedArrivalPath);
            }
            catch (Exception ex)
            {
                if (!_disposed)
                    AppLogger.Warn($"Background HID input collection lookup failed: addr=0x{address:X12}, error={ex.Message}", "MainViewModel");
            }

            RunOnUi(() =>
            {
                if (_hidReaderGenerations.GetValueOrDefault(address) == generation)
                {
                    _hidReaderLookupsInFlight.Remove(address);
                }

                if (_disposed || _isNewRemoteProbeActive ||
                    _hidReaderGenerations.GetValueOrDefault(address) != generation ||
                    !_bluetoothManager.IsDeviceReady(address))
                {
                    return;
                }

                if (_hidReaders.TryGetValue(address, out var current))
                {
                    if (current.IsRunning) return;
                    RemoveHidReader(address, current);
                }

                var currentDevice = KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == address) ?? device;
                StartHidReaderWithInfo(currentDevice, info);
            });
        });
    }

    private void StartHidReaderWithInfo(RemoteDevice device, HidDeviceInfo? info)
    {
        ulong address = device.BluetoothAddress;
        if (info == null)
        {
            AppLogger.Debug($"HID input collection unavailable: addr=0x{address:X12}, model={device.ModelType}", "MainViewModel");
            return;
        }
        AppLogger.Info($"HID input collection selected: addr=0x{address:X12}, model={device.ModelType}, vid={info.VendorId?.ToString("X4") ?? "unavailable"}, pid={info.ProductId?.ToString("X4") ?? "unavailable"}, hidVersion={info.VersionNumber?.ToString("X4") ?? "unavailable"}, usagePage=0x{info.UsagePage:X4}, usage=0x{info.Usage:X4}, reportLengths(input/output/feature)={info.InputReportByteLength}/{info.OutputReportByteLength}/{info.FeatureReportByteLength}", "MainViewModel");
        device.HidDevicePath = info.Path;
        device.HidUsagePage = info.UsagePage;
        device.HidUsage = info.Usage;
        device.HidReportLength = info.InputReportByteLength;
        var reader = new HidDeviceReader();
        _hidReaders[address] = reader;
        reader.ButtonEvent += (button, down) => RunOnUi(() =>
        {
            if (_hidReaders.GetValueOrDefault(address) == reader)
                HandleDeviceButton(address, button, down, InputSource.HidReader);
        });
        reader.PhysicalVoiceKeyStateChanged += isDown => RunOnUi(() =>
        {
            if (!isDown || (_hidReaders.GetValueOrDefault(address) == reader && _bluetoothManager.IsDeviceReady(address)))
                _bluetoothManager.NotifyHidVoiceSearchFallback(address, isDown, HidVoiceSearchSource.HidReader);
        });
        reader.ReadEnded += () => RunOnUi(() => RemoveHidReader(address, reader));
        if (!reader.Start(info.Path, info.InputReportByteLength, device.ModelType, info))
        {
            _hidReaders.Remove(address);
            reader.Dispose();
        }
    }

    private void RemoveHidReader(ulong address, HidDeviceReader reader)
    {
        if (_hidReaders.GetValueOrDefault(address) != reader) return;
        BumpHidReaderGeneration(address);
        _hidReaders.Remove(address);
        reader.Dispose();
        ClearObservedButtonSources(address, InputSource.HidReader);
        ResetDeviceGestures(address);
    }

    private void LogRemoteShortcutConfiguration(RemoteDevice device)
    {
        var inputTool = GetEffectiveInputToolConfig();
        var shortcuts = new List<string>();
        foreach (var mapping in device.Mappings ?? [])
        {
            foreach (var trigger in Enum.GetValues<ButtonTrigger>())
            {
                var assignment = mapping.GetEffectiveAction(trigger);
                if (assignment.Action == ButtonAction.CustomShortcut && !string.IsNullOrWhiteSpace(assignment.Shortcut))
                {
                    shortcuts.Add($"{mapping.Button}/{trigger}={assignment.Shortcut}");
                }
                else if (assignment.Action == ButtonAction.CustomShortcutSequence &&
                         ButtonActionCatalog.FormatShortcutSequenceDisplay(assignment, includeDelay: true) is { } sequenceSummary)
                {
                    shortcuts.Add($"{mapping.Button}/{trigger}={sequenceSummary}");
                }
                else if (ButtonActionCatalog.GetExecutionShortcut(assignment.Action) is { } presetShortcut)
                {
                    shortcuts.Add($"{mapping.Button}/{trigger}={presetShortcut}");
                }
            }
        }
        AppLogger.Info($"Remote shortcut configuration: addr=0x{device.BluetoothAddress:X12}, model={device.ModelType}, tool={inputTool.Tool}, trigger={inputTool.TriggerMode}, voiceShortcut='{inputTool.Shortcut}', mappedShortcuts=[{string.Join(", ", shortcuts)}]", "MainViewModel");
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess()) dispatcher.BeginInvoke(action);
        else action();
    }

    private void OnGattButtonEvent(ulong address, RemoteButton button, bool isDown)
    {
        RunOnUi(() => HandleDeviceButton(address, button, isDown, InputSource.Gatt));
    }

    private void OnConnectionDisplayStateChanged(ulong address, RemoteConnectionDisplayState state) => RunOnUi(() =>
    {
        UpdateConnectedDeviceName(_bluetoothManager.IsConnected, _bluetoothManager.ConnectedDeviceName);
    });

    private void OnConnectionStatusChanged(ulong address, bool connected, string name) => RunOnUi(() =>
    {
        var (anyConnected, connectedAddresses) = UpdateConnectedDeviceName(connected, name);

        if (!connected)
        {
            foreach (var device in KnownRemotes().Where(device =>
                address == 0 ? !_bluetoothManager.IsDeviceReady(device.BluetoothAddress) : device.BluetoothAddress == address))
            {
                device.OrdinaryButtonCapture = OrdinaryButtonCaptureStatus.Unverified;
                device.OrdinaryButtonCaptureSources = OrdinaryButtonCaptureSource.None;
            }

            bool matchesActiveVoice = address == 0 || !anyConnected || _activeVoiceSession?.DeviceAddress == address;
            if (matchesActiveVoice)
            {
                lock (_voiceLifecycleLock)
                {
                    if (address == 0 || !anyConnected || _liveVoiceAddress == address)
                    {
                        _liveVoiceAddress = 0;
                        _liveVoiceToken = 0;
                    }
                }
                IsVoiceActive = false;
                CurrentAudioLevel = 0;
                ReleaseHeldVoiceShortcut();
                CloseAllOverlays();
                ApplyPendingVoiceInputModeChange();
                IntegrationsVm.RefreshBusyState();
            }

            if (!anyConnected || address == 0)
            {
                DisposeWudfTapReceivers();
                ClearObservedButtonSources();
                ResetGestures();
                _rawInputReceiver.ResetDeviceState();
            }
            else
            {
                DisposeWudfTapReceiver(address);
                ClearObservedButtonSources(address);
                ResetDeviceGestures(address);
                foreach (var handle in _rawAddresses.Where(pair => pair.Value == address).Select(pair => pair.Key).ToArray())
                {
                    _rawInputReceiver.ResetDeviceState(handle);
                    _rawAddresses.Remove(handle);
                }
            }
        }

        // The selection is the mapping editor's selection, independent of connection state.
        if (_bluetoothManager is not MultiRemoteBluetoothManager && connected)
        {
            ulong resolvedAddr = address != 0 ? address : _bluetoothManager.ConnectedDeviceAddress;
            var device = KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == resolvedAddr)
                ?? _configService.Current.Devices.FirstOrDefault(d => d.Id == _configService.Current.SelectedDeviceId);
            if (device != null)
            {
                _configService.Update(cfg => cfg.SelectedDeviceId = device.Id, save: false);
                _bluetoothManager.VoiceButtonMode = device.VoiceButtonMode;
                _bluetoothManager.CurrentGain = device.Gain;
                MappingVm.SyncSelectedDeviceWithConfig();
            }
        }
        DevicesVm.Reload();
        MappingVm.SyncDeviceOrder();
        RefreshInputSources();
    });

    private void OnAudioLevelChanged(ulong address, float level)
    {
        if (!_isMainWindowOpen && ActiveOnboardingVm == null)
            return;

        if (address != 0 && _bluetoothManager.VoiceDeviceAddress is { } activeOwner && activeOwner != 0 && activeOwner != address)
            return;

        if (System.Windows.Application.Current?.Dispatcher != null && !System.Windows.Application.Current.Dispatcher.CheckAccess())
        {
            System.Windows.Application.Current.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, () =>
            {
                CurrentAudioLevel = level;
            });
        }
        else
        {
            CurrentAudioLevel = level;
        }
    }

    private void OnVoiceSessionStarted(ulong address)
    {
        ulong owner = address != 0 ? address : _bluetoothManager.VoiceDeviceAddress;
        if (owner != 0)
        {
            _bluetoothManager.NotifyRemoteActivity(owner);
        }
        Action? releaseAudio = _bluetoothManager.CaptureVoiceAudioRelease(owner);
        long token;
        lock (_voiceLifecycleLock)
        {
            token = ++_voiceEventSeq;
            _liveVoiceAddress = owner;
            _liveVoiceToken = token;
        }

        void Update()
        {
            lock (_voiceLifecycleLock)
            {
                if (_liveVoiceToken != token) return;
            }

            IsVoiceActive = true;
            MappingVm.IsVoiceActive = true;
            IntegrationsVm.RefreshBusyState();
            if (_activeWarningKind == WarningKind.Audio)
            {
                _activeWarningKind = WarningKind.None;
                WarningBannerMessage = string.Empty;
                WarningBannerActionText = string.Empty;
            }
            if (ActiveOnboardingVm is { } onboarding && (onboarding.CurrentWizardStep != WizardStep.TranscriptionVerify ||
                (owner != 0 && onboarding.SelectedDevice is { BluetoothAddress: not 0 } selected && selected.BluetoothAddress != owner)))
            {
                return;
            }

            // Clean up any orphaned prior session that wasn't closed on the UI thread yet
            if (_activeVoiceSession != null)
            {
                ReleaseHeldVoiceShortcut();
                CloseAllOverlays();
            }

            var currentConfig = GetEffectiveInputToolConfig();
            ActiveVoiceSession session;
            AppFocusTarget? focusTarget = null;
            if (ActiveOnboardingVm == null)
            {
                var foreground = AppComposerFocusForTest.CaptureForeground();
                var voiceTarget = ResolveVoiceTarget(foreground, currentConfig);
                string globalContext = voiceTarget.IsAppNative ? string.Empty : $" {VoiceModeDiagnostic}";
                AppLogger.Info($"VOICE TARGET resolved={voiceTarget.DiagnosticDescription}{globalContext}", "MainViewModel");
                session = new ActiveVoiceSession(
                    DeviceAddress: owner,
                    Token: token,
                    TriggerMode: voiceTarget.TriggerMode,
                    Shortcut: voiceTarget.Shortcut,
                    Tool: voiceTarget.Tool,
                    UsesUsbIp: voiceTarget.UsesUsbIp,
                    ReleaseAudio: releaseAudio,
                    IsAppNative: voiceTarget.IsAppNative,
                    AppNativeEntryId: voiceTarget.EntryId,
                    AppNativeName: voiceTarget.IntegrationName,
                    PinnedWindow: voiceTarget.PinnedWindow,
                    PinnedProcessId: voiceTarget.PinnedProcessId);
                focusTarget = foreground is { } fg
                    ? AppComposerFocusForTest.ResolveFocusTarget(fg, _configService.Current)
                    : AppComposerFocusForTest.Capture(_configService.Current);
            }
            else
            {
                session = new ActiveVoiceSession(
                    DeviceAddress: owner,
                    Token: token,
                    TriggerMode: currentConfig.TriggerMode,
                    Shortcut: currentConfig.Shortcut,
                    Tool: currentConfig.Tool,
                    UsesUsbIp: currentConfig.UsesUsbIpShortcut,
                    ReleaseAudio: releaseAudio);
            }
            SetActiveVoiceSession(session);
            ActiveOnboardingVm?.BeginTranscriptionTrial();
            AppLogger.Info($"Voice session started: Device=0x{owner:X12}, Tool={session.Tool}, AppNative={session.IsAppNative} ({session.AppNativeName ?? "none"}), Mode={session.TriggerMode}, Shortcut='{session.Shortcut}'", "MainViewModel");
            if (focusTarget is { } target)
                _pendingVoiceShortcutTask = PrepareAppFocusAsync(session, target);
            else
                _pendingVoiceShortcutTask = StartVoiceShortcutAsync(session);
        }

        if (System.Windows.Application.Current?.Dispatcher != null && !System.Windows.Application.Current.Dispatcher.CheckAccess())
        {
            System.Windows.Application.Current.Dispatcher.BeginInvoke(Update);
        }
        else
        {
            Update();
        }
    }

    private void OnVoiceSessionEnded(ulong address)
    {
        long endedToken = 0;
        lock (_voiceLifecycleLock)
        {
            if (address == 0 || _liveVoiceAddress == address || _liveVoiceAddress == 0)
            {
                endedToken = _liveVoiceToken;
                _liveVoiceAddress = 0;
                _liveVoiceToken = 0;
            }
        }

        void Update()
        {
            if (_activeVoiceSession is { } session)
            {
                bool matchesAddress = address == 0 || session.DeviceAddress == 0 || session.DeviceAddress == address;
                bool matchesToken = endedToken == 0 || session.Token == endedToken;
                if (!matchesAddress || !matchesToken)
                {
                    AppLogger.Debug($"Ignoring stale VoiceSessionEnded for 0x{address:X12} (active=0x{session.DeviceAddress:X12}, token={session.Token}, endedToken={endedToken})", "MainViewModel");
                    return;
                }

                CancelPendingAppFocus();
                IsVoiceActive = false;
                MappingVm.IsVoiceActive = false;
                CurrentAudioLevel = 0f;
                lock (_voiceLifecycleLock)
                {
                    _activeVoiceSession = null;
                }
                AppLogger.Info($"Voice session ended: Device=0x{session.DeviceAddress:X12}, Mode={session.TriggerMode}, Shortcut='{session.Shortcut}'", "MainViewModel");
                EndVoiceShortcut(session, allowAsync: true);
            }
            else if (_liveVoiceToken == 0)
            {
                IsVoiceActive = false;
                MappingVm.IsVoiceActive = false;
                CurrentAudioLevel = 0f;
            }
            ApplyPendingVoiceInputModeChange();
            IntegrationsVm.RefreshBusyState();
        }

        if (System.Windows.Application.Current?.Dispatcher != null && !System.Windows.Application.Current.Dispatcher.CheckAccess())
        {
            System.Windows.Application.Current.Dispatcher.BeginInvoke(Update);
        }
        else
        {
            Update();
        }
    }

    private void OnVoiceButtonPressed(ulong address)
    {
        ulong resolved = address != 0 ? address :
            (_bluetoothManager.VoiceDeviceAddress != 0 ? _bluetoothManager.VoiceDeviceAddress : _bluetoothManager.ConnectedDeviceAddress);
        if (resolved != 0)
        {
            _bluetoothManager.NotifyRemoteActivity(resolved);
        }
        RunOnUi(() =>
        {
            var device = KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == resolved);
            if (ActiveOnboardingVm is { CurrentWizardStep: WizardStep.ButtonTest } onboarding)
                onboarding.NotifyButtonPressed(RemoteButton.Voice, resolved);
            else if (ActiveOnboardingVm == null && device != null)
                ShowMappingPress(RemoteButton.Voice, true, device);
        });
    }

    partial void OnActivePageNameChanged(string value)
    {
        OnPropertyChanged(nameof(SidebarActiveSection));
        _ = AboutVm.SetUpdatePageActiveAsync(value == "About");
        ResetGestures();
        if (value == "General")
        {
            GeneralVm.RefreshState();
        }
        else if (value is "Permissions" or "Environment")
        {
            EnvironmentVm.RefreshStatus();
        }
        else if (value is "Devices" or "Connection")
        {
            // Device view active
        }
        else if (value == "Mapping")
        {
            MappingVm.LoadMappings();
        }
        else if (value == "CommonPhrases")
        {
            CommonPhrasesVm.Refresh();
        }
        else if (value == "Integrations")
        {
            IntegrationsVm.Reload();
        }
        else if (value == "AppIntegration")
        {
            AppIntegrationVm.LoadIntegrations();
        }
    }

    private void OnAppIntegrationSettingsChanged()
    {
        CancelPendingAppFocus();
    }

    internal bool RawInputRegistered { get; set; }
    private bool _isNewRemoteProbeActive;
    private ulong[] _probeSuspendedConnectedAddresses = [];

    internal bool IsNewRemoteProbeActive => _isNewRemoteProbeActive;

    internal void SuspendForNewRemoteProbe()
    {
        if (_isNewRemoteProbeActive) return;
        _isNewRemoteProbeActive = true;
        CancelPendingAppFocus();
        _probeSuspendedConnectedAddresses = _probeSuspendedConnectedAddresses
            .Concat(_bluetoothManager.ConnectedDeviceAddresses)
            .Where(addr => addr != 0)
            .Distinct()
            .ToArray();
        _bluetoothManager.StopScanning();
        _bluetoothManager.SetAutoReconnectTargets([]);
        _bluetoothManager.Disconnect();

        foreach (var entry in _hidReaders.ToArray())
        {
            RemoveHidReader(entry.Key, entry.Value);
        }
        foreach (ulong pendingAddr in _hidReaderLookupsInFlight.ToArray())
        {
            BumpHidReaderGeneration(pendingAddr);
        }

        DisposeWudfTapReceivers();
        _readyAddresses.Clear();
        ClearObservedButtonSources();
        ResetGestures();
    }

    internal void ResumeAfterNewRemoteProbe(IntPtr rawInputHwnd)
    {
        if (!_isNewRemoteProbeActive) return;
        _isNewRemoteProbeActive = false;

        if (rawInputHwnd != IntPtr.Zero)
        {
            RegisterRawInput(rawInputHwnd);
        }

        var savedAddresses = _configService.Current.Devices
            .Where(d => d.BluetoothAddress != 0)
            .Select(d => d.BluetoothAddress)
            .Distinct()
            .ToArray();
        _bluetoothManager.SetAutoReconnectTargets(savedAddresses);

        if (ActiveOnboardingVm == null)
        {
            ReconnectProbeSuspendedDevices(savedAddresses);
        }
        else if (ActiveOnboardingVm.SelectedDevice is { BluetoothAddress: not 0 } selected &&
                 _probeSuspendedConnectedAddresses.Contains(selected.BluetoothAddress))
        {
            _probeSuspendedConnectedAddresses = _probeSuspendedConnectedAddresses
                .Where(addr => addr != selected.BluetoothAddress)
                .ToArray();
            if (!_bluetoothManager.IsDeviceReady(selected.BluetoothAddress))
            {
                _ = _bluetoothManager.ConnectAsync(selected.BluetoothAddress);
            }
        }

        RefreshInputSources();
        DevicesVm.Reload();
    }

    private void ReconnectProbeSuspendedDevices(ulong[] savedAddresses)
    {
        var pending = _probeSuspendedConnectedAddresses;
        _probeSuspendedConnectedAddresses = [];
        foreach (ulong addr in pending)
        {
            if (addr != 0 && savedAddresses.Contains(addr) && !_bluetoothManager.IsDeviceReady(addr))
            {
                _ = _bluetoothManager.ConnectAsync(addr);
            }
        }
    }

    private void ReconnectDeferredProbeDevicesAfterOnboarding()
    {
        if (_isNewRemoteProbeActive || _probeSuspendedConnectedAddresses.Length == 0) return;

        var savedAddresses = _configService.Current.Devices
            .Where(d => d.BluetoothAddress != 0)
            .Select(d => d.BluetoothAddress)
            .Distinct()
            .ToArray();
        _bluetoothManager.SetAutoReconnectTargets(savedAddresses);
        ReconnectProbeSuspendedDevices(savedAddresses);
    }

    public void RegisterRawInput(IntPtr hwnd)
    {
        RawInputRegistered = _rawInputReceiver.Register(hwnd);
    }

    public void ProcessRawInput(IntPtr lParam)
    {
        if (_isNewRemoteProbeActive) return;
        _rawInputReceiver.ProcessMessage(lParam);
    }

    internal void HandleRawButtonEvent(IntPtr hDevice, RemoteButton button, bool isDown) => OnRawButtonEvent(hDevice, button, isDown);

    private RemoteDevice? ResolveRawSource(IntPtr handle, string path) =>
        KnownRemotes().FirstOrDefault(device => _bluetoothManager.IsDeviceReady(device.BluetoothAddress) &&
            RawInputReceiver.EvaluateDeviceMatch(_bluetoothManager.GetDeviceContainerId(device.BluetoothAddress) ?? device.ContainerId,
                handle, path, device.BluetoothAddress, requireExactIdentity: true));

    private RemoteModelType ResolveRawModelType(IntPtr handle, string path)
    {
        if (_rawAddresses.TryGetValue(handle, out ulong address) &&
            KnownRemotes().FirstOrDefault(device => device.BluetoothAddress == address) is { } known)
            return known.ModelType;
        return ResolveRawSource(handle, path)?.ModelType ?? RemoteModelType.Unknown;
    }

    internal bool IsTargetDevice(IntPtr handle, string path)
    {
        if (_rawAddresses.TryGetValue(handle, out ulong address) &&
            _bluetoothManager.IsDeviceReady(address)) return true;
        if (_nonTargetRawHandles.Contains(handle)) return false;
        var device = ResolveRawSource(handle, path);
        if (device == null)
        {
            _nonTargetRawHandles.Add(handle);
            if (RawInputReceiver.IsKnownRemoteDevice(handle, path))
                AppLogger.Info($"RawInput remote identity unmatched: hDevice=0x{handle:X}, model={RawInputReceiver.InferModelTypeFromDevice(handle, path)}", "MainViewModel");
            return false;
        }
        _rawAddresses[handle] = device.BluetoothAddress;
        AppLogger.Info($"RawInput remote identity matched: hDevice=0x{handle:X}, addr=0x{device.BluetoothAddress:X12}, model={device.ModelType}", "MainViewModel");
        return true;
    }

    private void OnRawVoiceKeyStateChanged(IntPtr handle, bool isDown)
    {
        ulong source = _rawAddresses.GetValueOrDefault(handle);
        if (source != 0 && (!isDown || _bluetoothManager.IsDeviceReady(source)))
            _bluetoothManager.NotifyHidVoiceSearchFallback(source, isDown, HidVoiceSearchSource.RawInput);
    }

    private void OnRawButtonEvent(IntPtr handle, RemoteButton button, bool isDown)
    {
        if (_isNewRemoteProbeActive) return;
        if (handle != IntPtr.Zero && _rawAddresses.TryGetValue(handle, out ulong address))
            HandleDeviceButton(address, button, isDown, InputSource.RawInput);
    }

    internal void HandleDeviceButton(ulong address, RemoteButton button, bool isDown, InputSource source = InputSource.Direct)
    {
        if (_isNewRemoteProbeActive) return;
        if (source is InputSource.RawInput or InputSource.HidReader && IsWudfTapActive(address))
        {
            bool releaseOfActivePress = !isDown &&
                _buttonLogicalDown.GetValueOrDefault((address, button), false) &&
                _activePressSource.TryGetValue((address, button), out var activeSource) &&
                activeSource == source;
            if (!releaseOfActivePress)
            {
                LogButtonRoute("native HID disabled (hook-only)");
                return;
            }
        }
        if (!_bluetoothManager.IsDeviceReady(address))
        {
            LogButtonRoute("device not ready");
            return;
        }
        var sourceDevice = KnownRemotes().FirstOrDefault(device => device.BluetoothAddress == address);
        if (sourceDevice == null)
        {
            LogButtonRoute("unknown device");
            return;
        }
        _bluetoothManager.NotifyRemoteActivity(address);
        if (isDown && button is not (RemoteButton.Voice or RemoteButton.None))
            RecordOrdinaryButton(sourceDevice, button, source);

        if (ActiveOnboardingVm is { } activeOnboarding &&
            activeOnboarding.SelectedDevice?.BluetoothAddress != address)
        {
            LogButtonRoute("different remote selected in wizard");
            return;
        }

        bool wasDown = _buttonLogicalDown.GetValueOrDefault((address, button), false);

        // A promotion must still allow the source that opened a held press to close it.
        if (source != InputSource.Direct)
        {
            if (ResolveButtonChannel(sourceDevice, button, source, isDown, wasDown) is { } winner && winner != source)
            {
                bool releaseOfActivePress = !isDown && wasDown &&
                    _activePressSource.TryGetValue((address, button), out var activeSource) &&
                    activeSource == source;
                if (!releaseOfActivePress)
                {
                    LogButtonRoute($"suppressed lower-priority source (active={winner})");
                    return;
                }
            }
        }

        if (ActiveOnboardingVm is { } onboarding)
        {
            LogButtonRoute("routed to wizard");
            if (isDown)
            {
                onboarding.NotifyButtonPressed(button, address);
            }
            if (button != RemoteButton.Voice || onboarding.CurrentWizardStep is not
                (WizardStep.AudioTest or WizardStep.TranscriptionVerify)) return;
        }

        long now = GetTickCount64ForTest();
        if (!_dedup.TryGetValue(address, out var deviceDedup))
        {
            deviceDedup = new Dictionary<(RemoteButton, bool), (long, InputSource)>();
            _dedup[address] = deviceDedup;
        }
        if (wasDown == isDown)
        {
            LogButtonRoute("duplicate edge");
            return;
        }
        // Duplicate reports can arrive as a complete second burst after the first
        // source has released. Filter that second press, but every accepted press
        // must be allowed to end even when only a different source sees its release.
        if (isDown && !ButtonActionCatalog.IsDirectional(button) &&
            deviceDedup.TryGetValue((button, true), out var last) &&
            last.Source != source && now - last.Time < 150)
        {
            LogButtonRoute("duplicate press from another input source");
            return;
        }
        deviceDedup[(button, isDown)] = (now, source);
        _buttonLogicalDown[(address, button)] = isDown;
        if (isDown) _activePressSource[(address, button)] = source;
        else _activePressSource.Remove((address, button));

        ForegroundApplication? foreground = null;
        ButtonMapping? mapping = null;
        bool usesApplicationOverride = false;
        if (isDown && button != RemoteButton.Voice)
        {
            if (sourceDevice.ApplicationButtonProfiles.Count != 0) foreground = CaptureForegroundApplicationForTest();
            mapping = sourceDevice.ResolveButtonMapping(button, foreground?.ExecutablePath, foreground?.PackageFamilyName, out usesApplicationOverride);
        }
        if (ActiveOnboardingVm == null) ShowMappingPress(button, isDown, sourceDevice);

        string phraseSource = GetPhraseRoutingSource(address);
        if (_commonPhraseRouting.Claims(button, phraseSource))
        {
            var decision = _commonPhraseRouting.Handle(button, isDown, phraseSource);
            switch (decision.Action)
            {
                case CommonPhraseRoutingAction.Insert:
                    if (_wheelSession != null)
                    {
                        ExecuteShortcutWheelButton(address, decision.Button);
                    }
                    else
                    {
                        InsertCommonPhrase(decision.Button);
                    }
                    return;
                case CommonPhraseRoutingAction.Close:
                    if (_wheelSession != null)
                    {
                        AppLogger.Info($"Shortcut wheel overlay dismissed by button={decision.Button}, addr=0x{address:X12}, source={source}", "MainViewModel");
                        CloseShortcutWheelOverlay();
                    }
                    else
                    {
                        AppLogger.Info($"Common phrase overlay dismissed by button={decision.Button}, addr=0x{address:X12}, source={source}", "MainViewModel");
                        CloseCommonPhraseOverlay();
                    }
                    return;
                case CommonPhraseRoutingAction.Consumed:
                    return;
            }
        }

        if (button == RemoteButton.Voice)
        {
            HandleRemoteVoiceButton(sourceDevice, isDown);
            return;
        }

        if (IsMappingPreviewSuppressed())
        {
            LogButtonRoute(IsModalConfirmationOpen ? "modal confirmation open" : "mapping preview active");
            if (!isDown && _gestures.TryGetValue(address, out var activeGestures))
            {
                activeGestures.Reset();
            }
            return;
        }

        if (!isDown)
        {
            if (TryHandleDirectPassthrough(address, button, false, sourceDevice))
            {
                LogButtonRoute("direct passthrough release");
                return;
            }
            if (_gestures.TryGetValue(address, out var receivingGestures))
            {
                receivingGestures.HandleUp(button);
            }
            return;
        }

        if (wasDown) return;

        LogMappingResolution(sourceDevice, button, source, foreground, mapping, usesApplicationOverride);
        if (CanUseDirectPassthrough(address, sourceDevice.ModelType, source) &&
            TryHandleDirectPassthrough(address, button, true, sourceDevice, mapping, foreground, usesApplicationOverride))
        {
            if (_gestures.TryGetValue(address, out var pendingGestures)) pendingGestures.CancelButton(button);
            LogButtonRoute("direct passthrough");
            return;
        }

        if (!_gestures.TryGetValue(address, out var gestures))
        {
            gestures = new RemoteButtonGestures(ScheduleButtonGestureForTest, (btn, assignment) =>
            {
                if (_bluetoothManager.IsDeviceReady(address))
                    ExecuteMappedButton(address, btn, assignment);
            });
            _gestures[address] = gestures;
        }
        if (mapping is not null)
        {
            LogButtonRoute("mapping gesture queued");
            bool singleClickOnly = RemoteDevice.IsSingleClickOnlyButton(sourceDevice.ModelType, button);
            if (usesApplicationOverride && foreground is { } target)
            {
                gestures.HandleDown(
                    mapping,
                    stillForeground: () =>
                    {
                        var current = CaptureForegroundApplicationForTest();
                        return current is { } fg &&
                            (fg.ProcessId == target.ProcessId ||
                             (target.PackageFamilyName is not null &&
                              string.Equals(target.PackageFamilyName, fg.PackageFamilyName, StringComparison.OrdinalIgnoreCase)) ||
                             (target.ExecutablePath is not null &&
                              string.Equals(target.ExecutablePath, fg.ExecutablePath, StringComparison.OrdinalIgnoreCase)));
                    },
                    applicationScope: target.ExecutablePath,
                    singleClickOnly: singleClickOnly);
            }
            else if (sourceDevice.ApplicationButtonProfiles.Count != 0)
            {
                gestures.HandleDown(
                    mapping,
                    stillForeground: () =>
                    {
                        var current = CaptureForegroundApplicationForTest();
                        sourceDevice.ResolveButtonMapping(button, current?.ExecutablePath, current?.PackageFamilyName, out bool nowUsesOverride);
                        return !nowUsesOverride;
                    },
                    applicationScope: null,
                    singleClickOnly: singleClickOnly);
            }
            else
            {
                gestures.HandleDown(mapping, singleClickOnly: singleClickOnly);
            }
        }
        else LogButtonRoute("no mapping assigned");

        void LogButtonRoute(string outcome)
        {
            if (isDown && button != RemoteButton.Voice && _loggedButtonRoutes.Add((address, source, outcome)))
                AppLogger.Info($"Remote button routing: addr=0x{address:X12}, source={source}, button={button}, outcome={outcome}", "MainViewModel");
        }
    }

    /// <summary>
    /// Emits one diagnostic line per distinct key-mapping resolution. PFN and
    /// foreground application are included so it is possible to tell from the
    /// log whether an app-specific mapping matched by stable package identity
    /// or by legacy path fallback. Signatures are deduplicated per device to
    /// avoid flooding the log on repeated presses in the same application.
    /// </summary>
    internal void LogMappingResolution(
        RemoteDevice device,
        RemoteButton button,
        InputSource source,
        ForegroundApplication? foreground,
        ButtonMapping? mapping,
        bool usesApplicationOverride)
    {
        ulong address = device.BluetoothAddress;
        string? foregroundPath = foreground?.ExecutablePath;
        string foregroundExe = string.IsNullOrEmpty(foregroundPath) ? "<none>" : Path.GetFileName(foregroundPath);
        string foregroundPfn = foreground?.PackageFamilyName ?? "<none>";

        var matchedProfile = device.ApplicationButtonProfiles.FirstOrDefault(profile =>
            profile.Matches(foreground?.ExecutablePath, foreground?.PackageFamilyName));
        string matchReason = matchedProfile?.GetMatchReason(foreground?.ExecutablePath, foreground?.PackageFamilyName)
            ?? "<none>";
        string profilePfn = matchedProfile?.PackageFamilyName ?? "<none>";
        string resolvedAction = mapping?.GetEffectiveAction(ButtonTrigger.SingleClick).Action.ToString() ?? "<none>";

        var resolution = $"kind={(usesApplicationOverride ? "app" : "generic")}, profilePfn={profilePfn}, " +
            $"matchBy={matchReason}, action={resolvedAction}";
        string signature = $"{foregroundPath}|{foregroundPfn}|{resolution}";
        if (!_loggedMappingResolutions.Add((address, button, signature))) return;

        AppLogger.Info(
            $"Key mapping resolved: addr=0x{address:X12}, source={source}, button={button}, " +
            $"foregroundExe={foregroundExe}, foregroundPfn={foregroundPfn}, " +
            $"profiles={device.ApplicationButtonProfiles.Count}, {resolution}",
            "KeyMapping");
    }

    private void RecordOrdinaryButton(RemoteDevice sourceDevice, RemoteButton button, InputSource source)
    {
        ulong address = sourceDevice.BluetoothAddress;
        var captureSource = CaptureSource(source);
        if (source == InputSource.Gatt)
        {
            bool newlyObservedGatt = (sourceDevice.OrdinaryButtonCaptureSources & OrdinaryButtonCaptureSource.Gatt) == 0;
            if (!newlyObservedGatt) return;

            foreach (var device in KnownRemotes().Where(device => device.BluetoothAddress == address))
            {
                device.OrdinaryButtonCaptureSources |= OrdinaryButtonCaptureSource.Gatt;
            }

            AppLogger.Info($"Vendor GATT TV-control button decoded: addr=0x{address:X12}, button={button}", "MainViewModel");
            return;
        }

        bool newlyObserved = sourceDevice.OrdinaryButtonCapture != OrdinaryButtonCaptureStatus.Decoded ||
            (sourceDevice.OrdinaryButtonCaptureSources & captureSource) != captureSource;
        if (!newlyObserved) return;

        foreach (var device in KnownRemotes().Where(device => device.BluetoothAddress == address))
        {
            device.OrdinaryButtonCaptureSources |= captureSource;
            device.OrdinaryButtonCapture = OrdinaryButtonCaptureStatus.Decoded;
        }

        AppLogger.Info($"Ordinary button decoded: addr=0x{address:X12}, source={source}, button={button}", "MainViewModel");
    }

    private static bool IsClickToToggleVoiceDevice(RemoteDevice device) =>
        device.IsT1 || device.IsG10SProBT ||
        (device.SupportsVoiceButtonMode && device.VoiceButtonMode == G9N9NVoiceButtonMode.SmartToggle);

    private void StopHoldToTalkVoiceSessionOnForcedRelease(RemoteDevice device)
    {
        ulong address = device.BluetoothAddress;
        ulong owner = _bluetoothManager.VoiceDeviceAddress;
        if (owner != 0 && owner != address) return;
        if (IsClickToToggleVoiceDevice(device)) return;
        AppLogger.Info($"Forced release of Voice key on hold-to-talk remote; stopping voice session (addr=0x{address:X12})", "MainViewModel");
        _ = _bluetoothManager.StopVoiceSessionAsync(address);
    }

    private void HandleRemoteVoiceButton(RemoteDevice device, bool isDown)
    {
        ulong address = device.BluetoothAddress;
        ulong owner = _bluetoothManager.VoiceDeviceAddress;
        AppLogger.Info($"Remote voice key: addr=0x{address:X12}, isDown={isDown}, owner=0x{owner:X12}", "MainViewModel");
        if (owner != 0 && owner != address) return;
        bool clickToToggle = IsClickToToggleVoiceDevice(device);
        if (!clickToToggle)
        {
            if (isDown) _ = _bluetoothManager.StartVoiceSessionAsync(address);
            else _ = _bluetoothManager.StopVoiceSessionAsync(address);
        }
        else if (isDown)
        {
            if (_bluetoothManager.IsStreaming || _bluetoothManager.SessionState == BluetoothSessionState.Opening)
                _ = _bluetoothManager.StopVoiceSessionAsync(address);
            else
                _ = _bluetoothManager.StartVoiceSessionAsync(address);
        }
    }

    private void ExecuteMappedButton(ulong address, RemoteButton button, ConfiguredButtonAction assignment)
    {
        if (IsMappingPreviewSuppressed()) return;

        if (_executeMappingOverride != null)
            _executeMappingOverride(assignment);
        else
            ExecuteButtonAction(address, button, assignment);
    }

    private void ShowMappingPress(RemoteButton button, bool isDown, RemoteDevice? sourceDevice = null)
    {
        if (ActivePageName == "Mapping" && MappingVm.SelectedDevice != null)
        {
            if (sourceDevice != null &&
                sourceDevice.Id != MappingVm.SelectedDevice.Id &&
                sourceDevice.BluetoothAddress != MappingVm.SelectedDevice.BluetoothAddress)
            {
                return;
            }
            MappingVm.NotifyHardwareButtonState(button, isDown);
        }
    }

    private void ReleaseHeldVoiceShortcut()
    {
        CancelPendingAppFocus();
        ActiveVoiceSession? session;
        lock (_voiceLifecycleLock)
        {
            session = _activeVoiceSession;
            _activeVoiceSession = null;
        }
        if (session is { } activeSession)
        {
            EndVoiceShortcut(activeSession, allowAsync: false);
        }
        NativeInputSender.ReleaseAllHeldSyntheticKeys();
    }

    public void ResetVoiceState() => RunOnUi(() =>
    {
        AppLogger.Info("Manual voice state reset requested", "MainViewModel");
        CancelPendingAppFocus();
        ActiveVoiceSession? session;
        lock (_voiceLifecycleLock)
        {
            _liveVoiceAddress = 0;
            _liveVoiceToken = 0;
            session = _activeVoiceSession;
            _activeVoiceSession = null;
        }

        IsVoiceActive = false;
        MappingVm.IsVoiceActive = false;
        CurrentAudioLevel = 0f;
        CloseAllOverlays();

        // Pure reset: never emit a ClickToToggle stop click (which would flip an out-of-phase
        // third-party voice tool back ON). Still release any physically held HoldToTalk shortcut.
        if (session is { TriggerMode: VoiceTriggerMode.HoldToTalk } activeSession)
        {
            if (activeSession.ShortcutSent)
            {
                EndVoiceShortcut(activeSession, allowAsync: false);
            }
            NativeInputSender.ReleaseAllHeldSyntheticKeys();
        }

        _bluetoothManager.ResetVoiceState();
        ApplyPendingVoiceInputModeChange();
        IntegrationsVm.RefreshBusyState();
    });

    internal void CancelPendingAppFocus() => _pendingAppFocus?.Cancel();

    private async Task PrepareAppFocusAsync(ActiveVoiceSession session, AppFocusTarget target)
    {
        using var cancellation = new CancellationTokenSource();
        _pendingAppFocus = cancellation;
        var focus = AppComposerFocusForTest;
        AppFocusResult result;
        try
        {
            result = await focus.FocusAsync(target, IsVoiceLive, cancellation.Token)
                .WaitAsync(AppComposerFocus.FocusTimeout, cancellation.Token);
            if (cancellation.IsCancellationRequested)
            {
                StopUndispatchedVoiceSession(session);
                return;
            }
        }
        catch (TimeoutException)
        {
            cancellation.Cancel();
            result = AppFocusResult.TimedOut;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            StopUndispatchedVoiceSession(session);
            return;
        }
        catch (Exception error)
        {
            AppLogger.Error("Could not prepare the target for voice input", error, "MainViewModel");
            StopUndispatchedVoiceSession(session);
            return;
        }
        finally
        {
            if (ReferenceEquals(_pendingAppFocus, cancellation))
                _pendingAppFocus = null;
        }

        if (!focus.IsForeground(target))
            result = AppFocusResult.ForegroundChanged;

        AppLogger.Info($"Application integration focus: app={target.IntegrationId}, result={result}", "MainViewModel");
        if (result == AppFocusResult.ForegroundChanged)
        {
            if (StopUndispatchedVoiceSession(session))
                ActionFeedbackCenter.RecordFailure("voice_shortcut", AppLocalization.Get("Feedback_VoiceInput"), AppLocalization.Get("Feedback_Voice_ForegroundChanged"));
        }
        else if (IsVoiceLive())
        {
            await StartVoiceShortcutAsync(session);
        }

        bool IsVoiceLive()
        {
            lock (_voiceLifecycleLock)
            {
                return _liveVoiceToken == session.Token && _bluetoothManager.IsStreaming &&
                    (_liveVoiceAddress == 0 || _liveVoiceAddress == session.DeviceAddress);
            }
        }
    }

    internal ResolvedVoiceTarget ResolveVoiceTarget(CapturedForegroundApp? foreground, InputToolConfig globalConfig)
    {
        if (ActiveOnboardingVm == null &&
            foreground is { } fg &&
            AppIntegrationPolicy.ResolveActiveNativeVoice(
                _configService.Current,
                fg.ProcessName,
                fg.ExecutablePath,
                fg.PackageFamilyName) is { } active &&
            !string.IsNullOrWhiteSpace(active.Config.Shortcut))
        {
            return new ResolvedVoiceTarget(
                IsAppNative: true,
                EntryId: active.EntryId,
                IntegrationName: active.DisplayName,
                Shortcut: active.Config.Shortcut,
                TriggerMode: active.Config.RuntimeTriggerMode,
                Tool: TargetInputTool.Custom,
                UsesUsbIp: true,
                PinnedWindow: fg.Window,
                PinnedProcessId: fg.ProcessId);
        }

        return new ResolvedVoiceTarget(
            IsAppNative: false,
            EntryId: null,
            IntegrationName: null,
            Shortcut: globalConfig.Shortcut,
            TriggerMode: globalConfig.TriggerMode,
            Tool: globalConfig.Tool,
            UsesUsbIp: true,
            PinnedWindow: foreground?.Window ?? 0,
            PinnedProcessId: foreground?.ProcessId ?? 0);
    }

    private async Task StartVoiceShortcutAsync(ActiveVoiceSession session)
    {
        // Serialize behind any draining previous voice end task so stop/start pulses never collide.
        var drainingEnd = _pendingVoiceEndTask;
        if (!drainingEnd.IsCompleted)
        {
            try { await drainingEnd; }
            catch { }
        }

        lock (_voiceLifecycleLock)
        {
            if (_liveVoiceToken != session.Token || _activeVoiceSession?.Token != session.Token) return;
        }

        if (session.PinnedWindow != 0 &&
            session.PinnedProcessId != 0 &&
            !AppComposerFocusForTest.IsForeground(session.PinnedWindow, session.PinnedProcessId))
        {
            AppLogger.Info(
                $"Voice start cancelled: foreground changed (appNative={session.IsAppNative}, app={session.AppNativeName ?? session.AppNativeEntryId ?? "global"}, shortcut='{session.Shortcut}', addr=0x{session.DeviceAddress:X12})",
                "MainViewModel");
            if (StopUndispatchedVoiceSession(session))
                ActionFeedbackCenter.RecordFailure("voice_shortcut", AppLocalization.Get("Feedback_VoiceInput"), AppLocalization.Get("Feedback_Voice_ForegroundChanged"));
            return;
        }

        if (session.UsesUsbIp)
        {
            await _usbKeyboardDriver.PendingOperation;
            await _usbIpKeyboardIoGate.WaitAsync();
            try
            {
                lock (_voiceLifecycleLock)
                {
                    if (_liveVoiceToken != session.Token || _activeVoiceSession?.Token != session.Token) return;
                }
                if (session.PinnedWindow != 0 &&
                    session.PinnedProcessId != 0 &&
                    !AppComposerFocusForTest.IsForeground(session.PinnedWindow, session.PinnedProcessId))
                {
                    AppLogger.Info(
                        $"Voice start cancelled after USB/IP wait: foreground changed (appNative={session.IsAppNative}, app={session.AppNativeName ?? session.AppNativeEntryId ?? "global"}, shortcut='{session.Shortcut}', addr=0x{session.DeviceAddress:X12})",
                        "MainViewModel");
                    if (StopUndispatchedVoiceSession(session))
                        ActionFeedbackCenter.RecordFailure("voice_shortcut", AppLocalization.Get("Feedback_VoiceInput"), AppLocalization.Get("Feedback_Voice_ForegroundChanged"));
                    return;
                }
                DispatchVoiceShortcutLocked(session with { Keyboard = _usbKeyboardDriver.ReadyKeyboard });
            }
            finally
            {
                _usbIpKeyboardIoGate.Release();
            }
            return;
        }

        DispatchVoiceShortcutLocked(session);
    }

    private void DispatchVoiceShortcutLocked(ActiveVoiceSession session)
    {
        var (shortcutSent, failureReason) = SendVoiceShortcut(session);
        if (shortcutSent) session.ReleaseAudio?.Invoke();
        SetActiveVoiceSession(session with { ShortcutSent = shortcutSent });
        if (ActiveOnboardingVm is { CurrentWizardStep: WizardStep.TranscriptionVerify } activeOnboarding)
            activeOnboarding.RecordVoiceShortcutDispatch(shortcutSent, failureReason);
        if (!shortcutSent) StopUndispatchedVoiceSession(session);
    }

    private bool StopUndispatchedVoiceSession(ActiveVoiceSession session)
    {
        lock (_voiceLifecycleLock)
        {
            if (_liveVoiceToken != session.Token || _activeVoiceSession?.Token != session.Token ||
                !_bluetoothManager.IsStreaming) return false;
            _ = session.DeviceAddress == 0
                ? _bluetoothManager.StopVoiceSessionAsync()
                : _bluetoothManager.StopVoiceSessionAsync(session.DeviceAddress);
            return true;
        }
    }

    private static string? ShortcutRejectionKey(UsbShortcutResult result) => result switch
    {
        UsbShortcutResult.Conflict => "Feedback_Shortcut_Conflict",
        UsbShortcutResult.KeyLimit => "Feedback_Shortcut_KeyLimit",
        UsbShortcutResult.Unsupported => "Feedback_Shortcut_Unsupported",
        _ => null
    };

    private (bool Sent, string? FailureReason) SendVoiceShortcut(ActiveVoiceSession session)
    {
        if (string.IsNullOrWhiteSpace(session.Shortcut))
        {
            string reason = AppLocalization.Get("VoiceMode_Empty");
            AppLogger.Info($"Voice shortcut skipped: no shortcut configured (AppNative={session.IsAppNative}, addr=0x{session.DeviceAddress:X12})", "MainViewModel");
            ActionFeedbackCenter.RecordFailure("voice_shortcut", AppLocalization.Get("Feedback_VoiceInput"), reason);
            return (false, reason);
        }
        bool hold = session.TriggerMode == VoiceTriggerMode.HoldToTalk;
        bool administrator = IsAdministratorForTest();
        var usbKeyboard = session.UsesUsbIp && administrator ? session.Keyboard : null;
        var result = usbKeyboard?.SendShortcut(session.Shortcut, hold) ?? UsbShortcutResult.DeviceFailure;
        bool sent = session.UsesUsbIp
            ? result == UsbShortcutResult.Sent
            : hold ? SendVoiceShortcutDownForTest(session.Shortcut) : SendVoiceShortcutClickForTest(session.Shortcut);
        string backend = session.UsesUsbIp ? "USB/IP" : "SendInput";
        string? failureCode = sent
            ? null
            : !session.UsesUsbIp
                ? "SendInputFailed"
                : !administrator
                    ? "NotAdministrator"
                    : usbKeyboard == null
                        ? "KeyboardNotReady"
                        : result.ToString();
        AppLogger.Info($"{backend} voice shortcut start: Tool={session.Tool}, AppNative={session.IsAppNative} ({session.AppNativeName ?? "none"}), Mode={session.TriggerMode}, Shortcut='{session.Shortcut}', Success={sent}, Reason={failureCode ?? "none"}, Administrator={administrator}, KeyboardReady={usbKeyboard != null}, addr=0x{session.DeviceAddress:X12}", "MainViewModel");
        if (sent)
        {
            if (_activeWarningKind == WarningKind.UsbKeyboard) DismissWarningBanner();
            return (true, null);
        }

        if (ShortcutRejectionKey(result) is { } rejectionKey)
        {
            string rejection = AppLocalization.Get(rejectionKey);
            ActionFeedbackCenter.RecordFailure("voice_shortcut", AppLocalization.Get("Feedback_VoiceInput"), rejection);
            return (false, rejection);
        }

        string messageKey = session.UsesUsbIp
            ? !administrator
                ? "Feedback_Voice_UsbNeedAdmin"
                : usbKeyboard == null
                    ? "Feedback_Voice_UsbNotReady"
                    : "Feedback_Voice_UsbSendFailed"
            : "Feedback_Voice_SendInputFailed";
        string message = AppLocalization.Get(messageKey);
        string? recoveryKey = session.UsesUsbIp ? (administrator ? "Warning_Action_OpenPermissions" : "Warning_Action_RestartAdmin") : null;
        string? recoveryText = recoveryKey != null ? AppLocalization.Get(recoveryKey) : null;
        if (session.UsesUsbIp)
        {
            _usbKeyboardDriver.RefreshReadiness();
            _activeWarningKind = WarningKind.UsbKeyboard;
            _activeWarningUsbMessageKey = messageKey;
            _activeWarningUsbRecoveryKey = recoveryKey;
            ApplyActiveWarningLocalization();
        }
        ActionFeedbackCenter.RecordFailure(
            actionId: "voice_shortcut",
            actionName: AppLocalization.Get("Feedback_VoiceInput"),
            reason: message,
            recoveryActionText: recoveryText,
            recoveryAction: session.UsesUsbIp ? ExecuteWarningBannerAction : null);
        return (false, message);
    }

    private void EndVoiceShortcut(ActiveVoiceSession session, bool allowAsync = false)
    {
        if (!session.ShortcutSent)
            return;

        if (!session.UsesUsbIp)
        {
            EndVoiceShortcutCore(session);
            return;
        }

        // A toggle ends with a fresh click. Allow the current repair to finish before
        // choosing its sender, without blocking the dispatcher or holding the I/O gate.
        if (session.TriggerMode == VoiceTriggerMode.ClickToToggle &&
            session.Keyboard is { IsReady: false } && !_disposed)
        {
            _pendingVoiceEndTask = EndUsbIpVoiceShortcutAsync(session, _usbKeyboardDriver.PendingOperation);
            return;
        }

        if (_usbIpKeyboardIoGate.Wait(0))
        {
            try { EndVoiceShortcutCore(session); }
            finally { _usbIpKeyboardIoGate.Release(); }
            return;
        }

        if (allowAsync)
        {
            _pendingVoiceEndTask = EndUsbIpVoiceShortcutAsync(session);
            return;
        }

        bool acquired = _usbIpKeyboardIoGate.Wait(TimeSpan.FromMilliseconds(250));
        if (!acquired)
        {
            AppLogger.Warn(
                $"USB/IP voice shortcut end timed out waiting 250ms for I/O gate; proceeding synchronously: Tool={session.Tool}, Mode={session.TriggerMode}, Shortcut='{session.Shortcut}', addr=0x{session.DeviceAddress:X12}",
                "MainViewModel");
        }
        try { EndVoiceShortcutCore(session); }
        finally
        {
            if (acquired) _usbIpKeyboardIoGate.Release();
        }
    }

    private async Task EndUsbIpVoiceShortcutAsync(ActiveVoiceSession session, Task? repair = null)
    {
        lock (_voiceLifecycleLock) _pendingUsbVoiceEnds++;
        try
        {
            if (repair != null) await repair.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            await _usbIpKeyboardIoGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed) return;
                EndVoiceShortcutCore(session);
            }
            finally
            {
                _usbIpKeyboardIoGate.Release();
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("USB/IP voice shortcut end failed", ex, "MainViewModel");
            RunOnUi(() =>
            {
                if (_disposed) return;
                ActionFeedbackCenter.RecordFailure(
                    actionId: "voice_shortcut_end",
                    actionName: AppLocalization.Get("Feedback_VoiceInputEnd"),
                    reason: session.TriggerMode == VoiceTriggerMode.ClickToToggle
                        ? AppLocalization.Get("Feedback_Voice_StopToggleFailed")
                        : AppLocalization.Format("Feedback_Voice_EndFailed", "USB/IP"));
                _usbKeyboardDriver.RefreshReadiness();
            });
        }
        finally
        {
            lock (_voiceLifecycleLock) _pendingUsbVoiceEnds--;
            RunOnUi(() =>
            {
                if (_disposed) return;
                ApplyPendingVoiceInputModeChange();
                IntegrationsVm.RefreshBusyState();
            });
        }
    }

    private void EndVoiceShortcutCore(ActiveVoiceSession session)
    {
        bool hold = session.TriggerMode == VoiceTriggerMode.HoldToTalk;
        if (!hold &&
            session.IsAppNative &&
            session.PinnedWindow != 0 &&
            !AppComposerFocusForTest.IsForeground(session.PinnedWindow, session.PinnedProcessId))
        {
            AppLogger.Info(
                $"App-native voice stop tap skipped: foreground changed (app={session.AppNativeName ?? session.AppNativeEntryId}, shortcut='{session.Shortcut}', addr=0x{session.DeviceAddress:X12})",
                "MainViewModel");
            return;
        }

        // Detaching the original controller already releases its held keys.
        if (hold && session.Keyboard is { IsReady: false }) return;
        var usbKeyboard = hold ? session.Keyboard : _usbKeyboardDriver.ReadyKeyboard;
        bool sent = session.UsesUsbIp
            ? usbKeyboard != null && (hold ? usbKeyboard.SendUp(session.Shortcut) : usbKeyboard.SendClick(session.Shortcut))
            : hold ? SendVoiceShortcutUpForTest(session.Shortcut) : SendVoiceShortcutClickForTest(session.Shortcut);
        string backend = session.UsesUsbIp ? "USB/IP" : "SendInput";
        AppLogger.Info($"{backend} voice shortcut end: Tool={session.Tool}, AppNative={session.IsAppNative} ({session.AppNativeName ?? "none"}), Mode={session.TriggerMode}, Shortcut='{session.Shortcut}', Success={sent}, addr=0x{session.DeviceAddress:X12}", "MainViewModel");
        if (!sent)
        {
            RunOnUi(() =>
            {
                if (_disposed) return;
                ActionFeedbackCenter.RecordFailure(
                    actionId: "voice_shortcut_end",
                    actionName: AppLocalization.Get("Feedback_VoiceInputEnd"),
                    reason: !hold && session.UsesUsbIp
                        ? AppLocalization.Get("Feedback_Voice_StopToggleFailed")
                        : AppLocalization.Format("Feedback_Voice_EndFailed", backend));
                if (session.UsesUsbIp) _usbKeyboardDriver.RefreshReadiness();
            });
        }
    }

    private void FinishUsbKeyboardVoiceSession()
    {
        // A delayed disconnect notification must not stop a newer session.
        if (_activeVoiceSession is not { UsesUsbIp: true, Keyboard.IsReady: false } session) return;
        ReleaseHeldVoiceShortcut();
        _ = session.DeviceAddress == 0
            ? _bluetoothManager.StopVoiceSessionAsync()
            : _bluetoothManager.StopVoiceSessionAsync(session.DeviceAddress);
    }

    internal Func<IntPtr, string?> RawDevicePathResolverForTest { get; set; } = RawInputReceiver.GetDevicePath;

    private readonly record struct KnownRemoteArrivalSnapshot(
        ulong BluetoothAddress,
        RemoteModelType ModelType,
        Guid? ContainerId);

    public void HandleDeviceArrival(IntPtr hDevice)
    {
        AppLogger.Info($"Device arrival notification received for hDevice=0x{hDevice:X}", "MainViewModel");
        _nonTargetRawHandles.Remove(hDevice);
        _rawAddresses.Remove(hDevice);

        if (System.Windows.Application.Current?.Dispatcher == null)
        {
            string? path = RawDevicePathResolverForTest(hDevice);
            _rawInputReceiver.InvalidateDeviceCache(hDevice, path);
            ProcessDeviceArrivalClassification(hDevice, path);
            return;
        }

        // Pure in-memory cache invalidation on UI thread; never call GetDevicePath or CfgMgr32 here.
        _rawInputReceiver.InvalidateDeviceCache(hDevice, knownPath: null, resolveUncachedPath: false);
        if (hDevice == IntPtr.Zero)
        {
            return;
        }

        CancellationTokenSource? ctsToCancel = null;
        CancellationTokenSource newCts;
        CancellationToken newToken;
        lock (_deviceArrivalLock)
        {
            if (_disposed) return;
            _pendingDeviceArrivals.Add(hDevice);
            ctsToCancel = _deviceArrivalDebounceCts;
            newCts = new CancellationTokenSource();
            newToken = newCts.Token;
            _deviceArrivalDebounceCts = newCts;
        }

        if (ctsToCancel != null)
        {
            try { ctsToCancel.Cancel(); } catch { }
            try { ctsToCancel.Dispose(); } catch { }
        }

        _ = ProcessPendingDeviceArrivalsAsync(newCts, newToken);
    }

    private void ProcessDeviceArrivalClassification(IntPtr hDevice, string? path)
    {
        var (shouldNotify, targetAddress) = ClassifyHidArrival(hDevice, path);
        if (shouldNotify)
        {
            _bluetoothManager.NotifyHidDeviceArrival(targetAddress);
            if (targetAddress is ulong address && path != null && _bluetoothManager.IsDeviceReady(address) &&
                KnownRemotes().FirstOrDefault(device => device.BluetoothAddress == address) is { } remote)
            {
                Guid? container = _bluetoothManager.GetDeviceContainerId(address) ?? remote.ContainerId;
                if (RawInputReceiver.EvaluateDeviceMatch(container, hDevice, path, address, requireExactIdentity: true))
                {
                    EnsureHidReader(remote, path);
                    SyncWudfTapForReadyRemotes();
                }
            }
        }
    }

    private async Task ProcessPendingDeviceArrivalsAsync(CancellationTokenSource cts, CancellationToken token)
    {
        try
        {
            await Task.Delay(DeviceArrivalDebounceMs, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            IntPtr[] batch;
            lock (_deviceArrivalLock)
            {
                if (ReferenceEquals(_deviceArrivalDebounceCts, cts))
                {
                    _deviceArrivalDebounceCts = null;
                }
                if (_disposed || token.IsCancellationRequested || _pendingDeviceArrivals.Count == 0)
                {
                    batch = [];
                }
                else
                {
                    batch = [.. _pendingDeviceArrivals];
                    _pendingDeviceArrivals.Clear();
                }
            }
            try { cts.Dispose(); } catch { }
            if (batch.Length == 0) return;

            var remotes = KnownRemotes()
                .DistinctBy(d => d.BluetoothAddress)
                .Select(d => new KnownRemoteArrivalSnapshot(
                    d.BluetoothAddress,
                    d.ModelType,
                    _bluetoothManager.GetDeviceContainerId(d.BluetoothAddress) ?? d.ContainerId))
                .ToArray();

            if (remotes.Length == 0) return;

            var notifiedTargets = new HashSet<ulong>();
            bool notifiedAnyGeneric = false;
            var readyArrivals = new List<(ulong Address, IntPtr Handle, string Path, Guid? ContainerId)>();

            foreach (IntPtr hDevice in batch)
            {
                if (hDevice == IntPtr.Zero) continue;
                string? path = RawDevicePathResolverForTest(hDevice);
                if (string.IsNullOrWhiteSpace(path)) continue;
                _rawInputReceiver.InvalidateDeviceCache(hDevice, path, resolveUncachedPath: false);

                var (shouldNotify, targetAddress, exactContainerMatch) = ClassifyHidArrivalFromSnapshot(hDevice, path, remotes);
                if (!shouldNotify) continue;

                if (targetAddress is ulong specificAddress)
                {
                    if (notifiedTargets.Add(specificAddress))
                    {
                        _bluetoothManager.NotifyHidDeviceArrival(specificAddress);
                    }
                    if (exactContainerMatch && _bluetoothManager.IsDeviceReady(specificAddress))
                    {
                        var container = remotes.FirstOrDefault(r => r.BluetoothAddress == specificAddress).ContainerId;
                        readyArrivals.Add((specificAddress, hDevice, path, container));
                    }
                }
                else if (!notifiedAnyGeneric)
                {
                    notifiedAnyGeneric = true;
                    _bluetoothManager.NotifyHidDeviceArrival(null);
                }
            }

            if (readyArrivals.Count > 0)
            {
                RunOnUi(() =>
                {
                    if (_disposed || _isNewRemoteProbeActive) return;
                    foreach (var (address, _, path, _) in readyArrivals)
                    {
                        if (_bluetoothManager.IsDeviceReady(address) &&
                            KnownRemotes().FirstOrDefault(device => device.BluetoothAddress == address) is { } remote)
                        {
                            EnsureHidReader(remote, path);
                        }
                    }
                    SyncWudfTapForReadyRemotes();
                });
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Background HID arrival classification failed: {ex.Message}", "MainViewModel");
        }
    }

    private static (bool ShouldNotify, ulong? TargetAddress, bool ExactContainerMatch) ClassifyHidArrivalFromSnapshot(
        IntPtr hDevice,
        string? devicePath,
        KnownRemoteArrivalSnapshot[] remotes)
    {
        if (hDevice == IntPtr.Zero || string.IsNullOrWhiteSpace(devicePath) || remotes.Length == 0)
        {
            return (false, null, false);
        }

        foreach (var remote in remotes)
        {
            if (RawInputReceiver.EvaluateDeviceMatch(remote.ContainerId, hDevice, devicePath, remote.BluetoothAddress, requireExactIdentity: true))
            {
                return (true, remote.BluetoothAddress, true);
            }
        }

        if (RawInputReceiver.IsKnownRemoteDevice(hDevice, devicePath))
        {
            var inferredModel = RawInputReceiver.InferModelTypeFromDevice(hDevice, devicePath);
            if (inferredModel != RemoteModelType.Unknown)
            {
                var modelMatches = remotes.Where(r => r.ModelType == inferredModel).ToArray();
                if (modelMatches.Length == 1)
                {
                    return (true, modelMatches[0].BluetoothAddress, false);
                }
            }
            return (true, null, false);
        }

        return (false, null, false);
    }

    internal (bool ShouldNotify, ulong? TargetAddress) ClassifyHidArrival(IntPtr hDevice, string? devicePath)
    {
        var remotes = KnownRemotes()
            .DistinctBy(d => d.BluetoothAddress)
            .Select(d => new KnownRemoteArrivalSnapshot(
                d.BluetoothAddress,
                d.ModelType,
                _bluetoothManager.GetDeviceContainerId(d.BluetoothAddress) ?? d.ContainerId))
            .ToArray();
        var (shouldNotify, targetAddress, _) = ClassifyHidArrivalFromSnapshot(hDevice, devicePath, remotes);
        return (shouldNotify, targetAddress);
    }

    public void HandleSystemSuspend()
    {
        CancelPendingAppFocus();
        _lastSystemResumeTickMs = long.MinValue / 2;
    }

    public void HandleSystemResume()
    {
        long now = GetTickCount64ForTest();
        if (now - _lastSystemResumeTickMs < SystemResumeCoalesceWindowMs)
        {
            AppLogger.Debug("Coalesced duplicate system resume notification", "MainViewModel");
            return;
        }
        _lastSystemResumeTickMs = now;
        AppLogger.Info("System resume notification received; refreshing Bluetooth remote connections", "MainViewModel");
        _bluetoothManager.NotifySystemResume();
    }

    internal WindowsDiagnosticSnapshot BuildDiagnosticSnapshot()
    {
        var connectedAddresses = _bluetoothManager.ConnectedDeviceAddresses;
        var known = KnownRemotes().DistinctBy(d => d.BluetoothAddress).ToDictionary(d => d.BluetoothAddress);
        var modelDescriptions = new List<string>();

        foreach (ulong addr in connectedAddresses)
        {
            var modelType = known.TryGetValue(addr, out var dev) ? dev.ModelType.ToString() : "Unknown";
            var hwInfo = _bluetoothManager.GetDeviceInformation(addr);
            string hwDetail = !string.IsNullOrWhiteSpace(hwInfo?.ModelNumber)
                ? $"/{hwInfo.ModelNumber}"
                : string.Empty;
            string fwDetail = !string.IsNullOrWhiteSpace(hwInfo?.FirmwareRevision)
                ? $" fw={hwInfo.FirmwareRevision}"
                : string.Empty;
            string identity = $"addr=0x{addr:X12} name='{dev?.Name ?? "unknown"}'";
            string details = $"manufacturer='{hwInfo?.ManufacturerName ?? "unknown"}' " +
                $"vidPid={hwInfo?.VendorProductId ?? "unknown"} hid={hwInfo?.HidVersionText ?? "unknown"} " +
                $"hardware={hwInfo?.HardwareRevision ?? "unknown"} software={hwInfo?.SoftwareRevision ?? "unknown"} " +
                $"voice='{hwInfo?.VoiceProtocol ?? "unknown"}' audio='{hwInfo?.AudioFormat ?? "unknown"}' " +
                $"voiceMode={dev?.VoiceButtonMode.ToString() ?? "unknown"} " +
                $"buttonCapture={dev?.OrdinaryButtonCapture.ToString() ?? "unknown"} " +
                $"captureSources={dev?.OrdinaryButtonCaptureSources.ToString() ?? "None"}";
            modelDescriptions.Add($"{modelType}{hwDetail}{fwDetail} {identity} {details} {DescribeButtonChannels(dev)}");
        }

        if (modelDescriptions.Count == 0 &&
            _configService.Current.Devices.FirstOrDefault(d => d.Id == _configService.Current.SelectedDeviceId) is { } selected)
        {
            modelDescriptions.Add($"{selected.ModelType} (selected) addr=0x{selected.BluetoothAddress:X12} name='{selected.Name}' {DescribeButtonChannels(selected)}");
        }

        string remoteModelSummary = modelDescriptions.Count > 0 ? string.Join(", ", modelDescriptions) : "none";
        string logPath = AppLogger.CurrentLogFilePath;
        bool logExists = System.IO.File.Exists(logPath);
        long? logSize = null;
        if (logExists)
        {
            try { logSize = new System.IO.FileInfo(logPath).Length; } catch { }
        }

        var driverStatus = Platform.Windows.Audio.VirtualAudioAuditor.AuditCableInputDevice(forceRefresh: true);
        var cableOutputStatus = Platform.Windows.Audio.VirtualAudioAuditor.GetCableOutputStatus();
        EnvironmentVm.DriverStatus = driverStatus;
        EnvironmentVm.CableOutputStatus = cableOutputStatus;

        string wudfTapStatus = EnvironmentVm.WudfDevices.Count > 0
            ? string.Join("; ", EnvironmentVm.WudfDevices.Select(d => $"{d.DisplayTitle}: {d.DiagnosticLine}"))
            : EnvironmentVm.WudfStatusBadgeText;

        var cfg = _configService.Current;
        var input = cfg.InputTool;
        var enabledApps = AppIntegrationPolicy.BuildDiagnosticIntegrationSummaries(cfg);
        int appProfileCount = known.Values.Sum(d => d.ApplicationButtonProfiles.Count);
        string selectedRemoteId = string.IsNullOrWhiteSpace(cfg.SelectedDeviceId) ? "none" : cfg.SelectedDeviceId;

        return new WindowsDiagnosticSnapshot(
            AppVersion: AboutVm.AppVersion,
            OsVersion: Environment.OSVersion.VersionString,
            Architecture: AboutVm.Architecture,
            IsAdministrator: BluetoothAdapterHelper.IsAdministrator(),
            RemoteConnected: _bluetoothManager.IsConnected,
            ConnectedRemoteCount: connectedAddresses.Count,
            RemoteModel: remoteModelSummary,
            VirtualMicrophoneStatus: driverStatus.ToString(),
            CableOutputStatus: cableOutputStatus.ToString(),
            WudfTapStatus: wudfTapStatus,
            VoiceTool: input.Tool.ToString(),
            VoiceTriggerMode: input.TriggerMode.ToString(),
            VoiceShortcutName: string.IsNullOrWhiteSpace(input.Shortcut) ? "unknown" : input.Shortcut,
            PreferredAudioInput: string.IsNullOrWhiteSpace(input.PreferredAudioInputDevice) ? "default" : input.PreferredAudioInputDevice,
            RuntimeLogEnabled: AboutVm.DiagnosticLoggingEnabled,
            RuntimeLogAvailable: logExists,
            RuntimeLogPath: logPath,
            RuntimeLogSizeBytes: logSize,
            SystemUptimeSeconds: Environment.TickCount64 / 1000,
            AppLanguage: string.IsNullOrWhiteSpace(cfg.Language) ? "system" : cfg.Language,
            ColorMode: cfg.ColorMode.ToString(),
            OnboardingCompleted: cfg.HasCompletedOnboarding,
            OnboardingSkipped: cfg.HasSkippedOnboarding,
            SavedRemoteCount: cfg.Devices.Count,
            SelectedRemoteId: selectedRemoteId,
            UsbKeyboardStatus: _usbKeyboardDriver.StatusSummary,
            ActiveVoiceModeNumber: cfg.VoiceInputModes.Active == null ? null : cfg.VoiceInputModes.ActiveIndex + 1,
            VoiceUsesUsbIp: true,
            VoiceAutoStopMinutes: cfg.VoiceAutoStopMinutes,
            EnabledAppIntegrations: enabledApps,
            ApplicationButtonProfileCount: appProfileCount,
            SettingsSaveFailed: _configService.HasSaveFailure);
    }

    public void HandleDeviceRemoval(IntPtr hDevice)
    {
        AppLogger.Info($"Device removal notification received for hDevice=0x{hDevice:X}", "MainViewModel");
        lock (_deviceArrivalLock)
        {
            _pendingDeviceArrivals.Remove(hDevice);
        }
        _nonTargetRawHandles.Remove(hDevice);
        _rawInputReceiver.ResetDeviceState(hDevice);
        if (_rawAddresses.Remove(hDevice, out ulong address) && !_rawAddresses.ContainsValue(address))
        {
            ClearObservedButtonSources(address, InputSource.RawInput);
            ResetDeviceGestures(address);
        }
    }

    private static Action ScheduleButtonGesture(int delayMilliseconds, Action callback)
    {
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(delayMilliseconds)
        };
        timer.Tick += OnTick;
        timer.Start();
        return Cancel;

        void OnTick(object? sender, EventArgs args)
        {
            Cancel();
            callback();
        }

        void Cancel()
        {
            timer.Stop();
            timer.Tick -= OnTick;
        }
    }

    internal void ExecuteButtonAction(ulong address, RemoteButton button, ConfiguredButtonAction assignment)
    {
        if (!_bluetoothManager.IsConnected || ActiveOnboardingVm != null) return;

        string feedbackActionName = ButtonActionCatalog.FormatFeedbackActionName(
            assignment,
            id => _configService.Current.CustomApplications.FirstOrDefault(a =>
                string.Equals(a.Id, id, StringComparison.Ordinal))?.DisplayName);
        string feedbackActionId = assignment.Action.ToString();
        bool failureReported = false;

        switch (assignment.Action)
        {
            case ButtonAction.Disabled:
            case ButtonAction.DirectPassthrough:
            case ButtonAction.RepeatSingleClick:
                break;

            case ButtonAction.CustomShortcut:
                if (string.IsNullOrWhiteSpace(assignment.Shortcut))
                {
                    ActionFeedbackCenter.RecordFailure(feedbackActionId, feedbackActionName, AppLocalization.Get("Feedback_Shortcut_Unconfigured"));
                }
                else
                {
                    DispatchUnifiedShortcutClick(address, button, "custom shortcut", assignment.Shortcut, assignment.Action, feedbackActionId, feedbackActionName, LogDispatch);
                }
                break;

            case ButtonAction.CustomShortcutSequence:
                DispatchCustomShortcutSequence(address, button, assignment, feedbackActionId, feedbackActionName);
                break;

            case ButtonAction.CycleVoiceInputMode:
                CycleVoiceInputMode();
                break;

            case ButtonAction.SelectVoiceMode:
                if (assignment.VoiceModeIndex is not int index || index < 0 ||
                    index >= _configService.Current.VoiceInputModes.Entries.Count)
                {
                    ActionFeedbackCenter.RecordFailure(feedbackActionId, feedbackActionName, AppLocalization.Get("VoiceMode_Missing"));
                    break;
                }
                SwitchVoiceInputMode(index);
                break;

            case ButtonAction.DeleteLine:
                LogDispatch("delete line", SendDeleteLineUnified(out string deleteBackend), $", backend={deleteBackend}");
                break;

            case ButtonAction.ScrollUp:
            case ButtonAction.ScrollUpAtPointer:
            case ButtonAction.ScrollDown:
            case ButtonAction.ScrollDownAtPointer:
            {
                bool up = assignment.Action is ButtonAction.ScrollUp or ButtonAction.ScrollUpAtPointer;
                bool atPointer = assignment.Action is ButtonAction.ScrollUpAtPointer or ButtonAction.ScrollDownAtPointer;
                LogDispatch(up ? "scroll up" : "scroll down", NativeInputSender.SendMouseWheel(up ? 3 : -3, atPointer),
                    atPointer ? ", target=pointer, backend=SendInput" : ", target=window, backend=WM_MOUSEWHEEL");
                break;
            }

            case ButtonAction.LockScreen:
                LogDispatch("lock screen", NativeInputSender.TryLockWorkStation());
                break;

            case ButtonAction.SystemPower:
                LogDispatch("system power", NativeInputSender.TryRequestSystemPower());
                break;

            case ButtonAction.MinimizeWindow:
                LogDispatch("minimize window", NativeInputSender.TryMinimizeForegroundWindow());
                break;

            case ButtonAction.FocusInput:
                _ = TriggerExplicitInputFocusAsync(feedbackActionName);
                LogDispatch("focus input", true, reportSuccess: false);
                break;

            case ButtonAction.ContextMenu:
                DispatchUnifiedShortcutClick(address, button, "context menu", "Apps", assignment.Action, feedbackActionId, feedbackActionName, LogDispatch);
                break;

            case ButtonAction.OpenCommonPhrases:
                ToggleCommonPhraseOverlay(address);
                LogDispatch("open common phrases", true, reportSuccess: false);
                break;

            case ButtonAction.OpenShortcutWheel:
                ToggleShortcutWheelOverlay(address);
                LogDispatch("open shortcut wheel", true, reportSuccess: false);
                break;

            case ButtonAction.TextSnippet:
                if (string.IsNullOrEmpty(assignment.Text))
                {
                    ActionFeedbackCenter.RecordFailure(feedbackActionId, feedbackActionName, AppLocalization.Get("Feedback_Snippet_Empty"));
                }
                else
                {
                    LogDispatch("text snippet", CommonPhraseInserterForTest.InsertText(assignment.Text));
                }
                break;

            case ButtonAction.OpenUrl:
                LogDispatch("open url", OpenUrlForTest(assignment.Url, ReportLauncherFailure));
                break;

            case ButtonAction.OpenCustomApplication:
                var profile = _configService.Current.CustomApplications.FirstOrDefault(a =>
                    string.Equals(a.Id, assignment.ApplicationProfileId, StringComparison.Ordinal));
                bool hasArgs = !string.IsNullOrWhiteSpace(assignment.Arguments);
                LogDispatch("open custom application",
                    WindowsApplicationLauncher.LaunchOrActivateCustom(profile, assignment.Arguments, ReportLauncherFailure),
                    $", hasArgs={hasArgs}");
                break;

            default:
                if (ButtonActionCatalog.GetPresetApplication(assignment.Action) is { } presetApp)
                {
                    LogDispatch("open preset application",
                        WindowsApplicationLauncher.LaunchOrActivatePreset(
                            presetApp,
                            () => RequestActivateMainWindow?.Invoke(),
                            ReportLauncherFailure),
                        $", app={presetApp}");
                }
                else if (ButtonActionCatalog.GetMediaCommand(assignment.Action) is var mediaCmd && mediaCmd != MediaCommand.None)
                {
                    LogDispatch("media command", SendMediaForTest(mediaCmd), $", command={mediaCmd}");
                }
                else if (ButtonActionCatalog.GetExecutionShortcut(assignment.Action) is { } presetShortcut)
                {
                    DispatchUnifiedShortcutClick(address, button, "preset shortcut", presetShortcut, assignment.Action, feedbackActionId, feedbackActionName, LogDispatch);
                }
                break;
        }

        void ReportLauncherFailure(string reason)
        {
            failureReported = true;
            ActionFeedbackCenter.RecordFailure(feedbackActionId, feedbackActionName, reason);
        }

        void LogDispatch(string action, bool sent, string details = "", bool reportSuccess = true)
        {
            string lastDownSource = _dedup.TryGetValue(address, out var deviceDedup) &&
                deviceDedup.TryGetValue((button, true), out var lastDown)
                ? lastDown.Source.ToString()
                : "unknown";
            AppLogger.Info($"Mapped {action}: addr=0x{address:X12}, button={button}, lastDownSource={lastDownSource}{details}, sent={sent}", "MainViewModel");
            if (sent)
            {
                if (reportSuccess && ButtonActionCatalog.ShowsSuccessFeedback(assignment.Action))
                {
                    ActionFeedbackCenter.RecordSuccess(feedbackActionId, feedbackActionName);
                }
                return;
            }

            if (failureReported) return;

            ReportMappedActionSendFailure(feedbackActionId, feedbackActionName);
        }
    }

    private string GetLastDownSourceLabel(ulong address, RemoteButton button) =>
        _dedup.TryGetValue(address, out var deviceDedup) &&
        deviceDedup.TryGetValue((button, true), out var lastDown)
            ? lastDown.Source.ToString()
            : "unknown";

    private void ReportMappedActionSendFailure(string feedbackActionId, string feedbackActionName)
    {
        bool isAdmin = IsAdministratorForTest();
        string reason = AppLocalization.Get(isAdmin ? "Feedback_Action_AdminRejected" : "Feedback_Action_NeedAdminRejected");
        ActionFeedbackCenter.RecordFailure(
            feedbackActionId,
            feedbackActionName,
            reason,
            isAdmin ? null : AppLocalization.Get("Warning_Action_RestartAdmin"),
            isAdmin ? null : RestartAsAdministrator);
    }

    private long BeginNextShortcutSequence(ulong address)
    {
        long generation = Interlocked.Increment(ref _shortcutSequenceGeneration);
        Interlocked.Exchange(ref _pendingShortcutSequenceAddress, unchecked((long)address));
        Interlocked.Exchange(ref _cancelPendingShortcutSequence, null)?.Invoke();
        return generation;
    }

    private void CancelPendingShortcutSequence(ulong? address = null)
    {
        if (address is { } targetAddress &&
            Volatile.Read(ref _pendingShortcutSequenceAddress) != unchecked((long)targetAddress))
        {
            return;
        }
        Interlocked.Increment(ref _shortcutSequenceGeneration);
        Interlocked.Exchange(ref _pendingShortcutSequenceAddress, 0);
        Interlocked.Exchange(ref _cancelPendingShortcutSequence, null)?.Invoke();
    }

    private void DispatchCustomShortcutSequence(
        ulong address,
        RemoteButton button,
        ConfiguredButtonAction assignment,
        string feedbackActionId,
        string feedbackActionName)
    {
        string lastDownSource = GetLastDownSourceLabel(address, button);
        if (string.IsNullOrWhiteSpace(assignment.Shortcut))
        {
            AppLogger.Info(
                $"Mapped custom shortcut sequence ignored: addr=0x{address:X12}, button={button}, lastDownSource={lastDownSource}, reason=first_not_configured",
                "MainViewModel");
            ActionFeedbackCenter.RecordFailure(feedbackActionId, feedbackActionName, AppLocalization.Get("Feedback_ShortcutSequence_Unconfigured"));
            return;
        }
        if (string.IsNullOrWhiteSpace(assignment.SecondaryShortcut))
        {
            AppLogger.Info(
                $"Mapped custom shortcut sequence ignored: addr=0x{address:X12}, button={button}, lastDownSource={lastDownSource}, reason=second_not_configured",
                "MainViewModel");
            ActionFeedbackCenter.RecordFailure(feedbackActionId, feedbackActionName, AppLocalization.Get("Feedback_ShortcutSequence_Unconfigured"));
            return;
        }

        string first = assignment.Shortcut.Trim();
        string second = assignment.SecondaryShortcut.Trim();
        if (!ShortcutKeyParser.IsValid(first))
        {
            AppLogger.Info(
                $"Mapped custom shortcut sequence ignored: addr=0x{address:X12}, button={button}, lastDownSource={lastDownSource}, reason=first_invalid, shortcut='{first}'",
                "MainViewModel");
            ActionFeedbackCenter.RecordFailure(feedbackActionId, feedbackActionName, AppLocalization.Format("Mapping_ShortcutUnrecognized", first));
            return;
        }
        if (!ShortcutKeyParser.IsValid(second))
        {
            AppLogger.Info(
                $"Mapped custom shortcut sequence ignored: addr=0x{address:X12}, button={button}, lastDownSource={lastDownSource}, reason=second_invalid, shortcut='{second}'",
                "MainViewModel");
            ActionFeedbackCenter.RecordFailure(feedbackActionId, feedbackActionName, AppLocalization.Format("Mapping_ShortcutUnrecognized", second));
            return;
        }

        int delayMs = assignment.EffectiveSecondaryShortcutDelayMs;
        long generation = BeginNextShortcutSequence(address);
        bool firstSent = SendShortcutClickUnifiedSync(first, out string firstBackend);
        if (!firstSent)
        {
            AppLogger.Info(
                $"Mapped custom shortcut sequence failed: addr=0x{address:X12}, button={button}, lastDownSource={lastDownSource}, backend={firstBackend}, step=1, delay_ms={delayMs}, shortcut='{first}'",
                "MainViewModel");
            ReportMappedActionSendFailure(feedbackActionId, feedbackActionName);
            return;
        }

        if (delayMs == 0)
        {
            bool secondSent = SendShortcutClickUnifiedSync(second, out string secondBackend);
            AppLogger.Info(
                $"Mapped custom shortcut sequence completed: addr=0x{address:X12}, button={button}, lastDownSource={lastDownSource}, backend={firstBackend}/{secondBackend}, delay_ms=0, step1_success=True, step2_success={secondSent}, first='{first}', second='{second}'",
                "MainViewModel");
            if (secondSent)
            {
                if (ButtonActionCatalog.ShowsSuccessFeedback(assignment.Action))
                {
                    ActionFeedbackCenter.RecordSuccess(feedbackActionId, feedbackActionName);
                }
            }
            else
            {
                ReportMappedActionSendFailure(feedbackActionId, feedbackActionName);
            }
            return;
        }

        AppLogger.Info(
            $"Mapped custom shortcut sequence scheduled: addr=0x{address:X12}, button={button}, lastDownSource={lastDownSource}, step=2, delay_ms={delayMs}, first='{first}', second='{second}'",
            "MainViewModel");
        Action? scheduledCancel = null;
        scheduledCancel = ScheduleShortcutSequenceForTest(delayMs, () =>
        {
            if (_disposed || Volatile.Read(ref _shortcutSequenceGeneration) != generation)
            {
                AppLogger.Info(
                    $"Mapped custom shortcut sequence superseded: addr=0x{address:X12}, button={button}, step=2, delay_ms={delayMs}",
                    "MainViewModel");
                return;
            }
            Interlocked.CompareExchange(ref _cancelPendingShortcutSequence, null, scheduledCancel);
            Interlocked.CompareExchange(ref _pendingShortcutSequenceAddress, 0, unchecked((long)address));
            if (!_bluetoothManager.IsConnected || ActiveOnboardingVm != null || IsMappingPreviewSuppressed())
            {
                AppLogger.Info(
                    $"Mapped custom shortcut sequence cancelled: addr=0x{address:X12}, button={button}, step=2, delay_ms={delayMs}",
                    "MainViewModel");
                return;
            }

            bool secondSent = SendShortcutClickUnifiedSync(second, out string secondBackend);
            AppLogger.Info(
                $"Mapped custom shortcut sequence completed: addr=0x{address:X12}, button={button}, lastDownSource={lastDownSource}, backend={secondBackend}, delay_ms={delayMs}, step1_success=True, step2_success={secondSent}, first='{first}', second='{second}'",
                "MainViewModel");
            if (secondSent)
            {
                if (ButtonActionCatalog.ShowsSuccessFeedback(assignment.Action))
                {
                    ActionFeedbackCenter.RecordSuccess(feedbackActionId, feedbackActionName);
                }
            }
            else
            {
                ReportMappedActionSendFailure(feedbackActionId, feedbackActionName);
            }
        });
        if (Volatile.Read(ref _shortcutSequenceGeneration) == generation && !_disposed)
        {
            var previous = Interlocked.Exchange(ref _cancelPendingShortcutSequence, scheduledCancel);
            if (previous != null && !ReferenceEquals(previous, scheduledCancel))
            {
                previous();
            }
        }
        else
        {
            scheduledCancel?.Invoke();
        }
    }

    private bool SendShortcutClickUnifiedSync(string shortcut, out string backend)
    {
        if (IsAdministratorForTest() &&
            UsbIpKeyboard.TryEncodeShortcut(shortcut, out _, out _))
        {
            if (_usbKeyboardDriver.ReadyKeyboard is { } keyboard)
            {
                backend = "USB/IP";
                _usbIpKeyboardIoGate.Wait();
                try
                {
                    if (keyboard.SendClick(shortcut))
                        return true;
                }
                finally
                {
                    _usbIpKeyboardIoGate.Release();
                }
                _usbKeyboardDriver.RefreshReadiness();
                return false;
            }
        }
        backend = "SendInput";
        return SendShortcutClickForTest(shortcut);
    }

    private bool SendDeleteLineUnified(out string backend)
    {
        if (IsAdministratorForTest() && _usbKeyboardDriver.ReadyKeyboard is { } keyboard)
        {
            backend = "USB/IP";
            _usbIpKeyboardIoGate.Wait();
            try
            {
                if (keyboard.SendClick("Shift+Home") && keyboard.SendClick("Backspace"))
                    return true;
            }
            finally
            {
                _usbIpKeyboardIoGate.Release();
            }
            _usbKeyboardDriver.RefreshReadiness();
            return false;
        }
        backend = "SendInput";
        return NativeInputSender.SendDeleteLine();
    }

    private void DispatchUnifiedShortcutClick(
        ulong address,
        RemoteButton button,
        string actionLabel,
        string shortcut,
        ButtonAction buttonAction,
        string feedbackActionId,
        string feedbackActionName,
        Action<string, bool, string, bool> logDispatch)
    {
        if (IsAdministratorForTest() &&
            UsbIpKeyboard.TryEncodeShortcut(shortcut, out _, out _) &&
            _usbKeyboardDriver.CanSendOrStarting)
        {
            string lastDownSource = _dedup.TryGetValue(address, out var deviceDedup) &&
                deviceDedup.TryGetValue((button, true), out var lastDown)
                ? lastDown.Source.ToString()
                : "unknown";
            _pendingUsbIpShortcutTask = SendUsbIpShortcutAsync(
                address, button, actionLabel, shortcut, buttonAction, lastDownSource, feedbackActionId, feedbackActionName);
            return;
        }

        logDispatch(actionLabel, SendShortcutClickForTest(shortcut), $", shortcut='{shortcut}', backend=SendInput", true);
    }

    private async Task SendUsbIpShortcutAsync(
        ulong address,
        RemoteButton button,
        string actionLabel,
        string shortcut,
        ButtonAction buttonAction,
        string lastDownSource,
        string feedbackActionId,
        string feedbackActionName)
    {
        await _usbIpCustomShortcutGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;

            if (_usbKeyboardDriver.ReadyKeyboard == null && IsAdministratorForTest())
            {
                await _usbKeyboardDriver.PendingOperation.ConfigureAwait(false);
                if (_disposed) return;
            }

            bool sent;
            string? rejectionKey = null;
            string backend;
            await _usbIpKeyboardIoGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed) return;

                var keyboard = IsAdministratorForTest() ? _usbKeyboardDriver.ReadyKeyboard : null;
                if (keyboard != null)
                {
                    backend = "USB/IP";
                    var result = await Task.Run(() => keyboard.SendShortcut(shortcut, hold: false)).ConfigureAwait(false);
                    sent = result == UsbShortcutResult.Sent;
                    rejectionKey = ShortcutRejectionKey(result);
                }
                else
                {
                    backend = "SendInput (fallback)";
                    sent = SendShortcutClickForTest(shortcut);
                }
            }
            finally
            {
                _usbIpKeyboardIoGate.Release();
            }

            AppLogger.Info(
                $"Mapped {actionLabel}: addr=0x{address:X12}, button={button}, lastDownSource={lastDownSource}, shortcut='{shortcut}', backend={backend}, sent={sent}",
                "MainViewModel");

            RunOnUi(() =>
            {
                if (_disposed) return;
                if (sent)
                {
                    if (backend == "USB/IP" && _activeWarningKind == WarningKind.UsbKeyboard) DismissWarningBanner();
                    if (ButtonActionCatalog.ShowsSuccessFeedback(buttonAction))
                    {
                        ActionFeedbackCenter.RecordSuccess(feedbackActionId, feedbackActionName);
                    }
                }
                else if (rejectionKey != null)
                {
                    ActionFeedbackCenter.RecordFailure(feedbackActionId, feedbackActionName,
                        AppLocalization.Get(rejectionKey));
                }
                else if (backend == "USB/IP")
                {
                    ReportUsbIpCustomShortcutFailure(feedbackActionId, feedbackActionName, "Feedback_Shortcut_UsbSendFailed", "Warning_Action_OpenPermissions");
                }
                else
                {
                    ReportMappedActionSendFailure(feedbackActionId, feedbackActionName);
                }
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error($"USB/IP {actionLabel} dispatch failed", ex, "MainViewModel");
            RunOnUi(() =>
            {
                if (!_disposed)
                {
                    ReportUsbIpCustomShortcutFailure(feedbackActionId, feedbackActionName, "Feedback_Shortcut_UsbSendFailed", "Warning_Action_OpenPermissions");
                }
            });
        }
        finally
        {
            _usbIpCustomShortcutGate.Release();
        }
    }

    private void ReportUsbIpCustomShortcutFailure(
        string feedbackActionId,
        string feedbackActionName,
        string messageKey,
        string recoveryKey)
    {
        _usbKeyboardDriver.RefreshReadiness();
        _activeWarningKind = WarningKind.UsbKeyboard;
        _activeWarningUsbMessageKey = messageKey;
        _activeWarningUsbRecoveryKey = recoveryKey;
        ApplyActiveWarningLocalization();
        ActionFeedbackCenter.RecordFailure(
            actionId: feedbackActionId,
            actionName: feedbackActionName,
            reason: AppLocalization.Get(messageKey),
            recoveryActionText: AppLocalization.Get(recoveryKey),
            recoveryAction: ExecuteWarningBannerAction);
    }

    private async Task TriggerExplicitInputFocusAsync(string actionName)
    {
        var target = AppComposerFocusForTest.CaptureForegroundForExplicitFocus(_configService.Current);
        if (target == null)
        {
            ActionFeedbackCenter.RecordFailure(nameof(ButtonAction.FocusInput), actionName, AppLocalization.Get("Feedback_Focus_Unsupported"));
            return;
        }
        try
        {
            var result = await AppComposerFocusForTest.FocusAsync(target.Value, () => true, CancellationToken.None).ConfigureAwait(false);
            if (result is AppFocusResult.ExistingInput or AppFocusResult.ComposerFocused)
            {
                ActionFeedbackCenter.RecordSuccess(nameof(ButtonAction.FocusInput), actionName);
            }
            else if (result != AppFocusResult.ForegroundChanged)
            {
                ActionFeedbackCenter.RecordFailure(nameof(ButtonAction.FocusInput), actionName, AppLocalization.Get("Feedback_Focus_CaretNotFound"));
            }
        }
        catch
        {
            ActionFeedbackCenter.RecordFailure(nameof(ButtonAction.FocusInput), actionName, AppLocalization.Get("Feedback_Focus_Failed"));
        }
    }

    internal void ToggleCommonPhraseOverlay(ulong address)
    {
        string source = GetPhraseRoutingSource(address);
        if (_isCommonPhraseOverlayOpen && string.Equals(_commonPhraseRouting.Owner, source, StringComparison.Ordinal))
        {
            CloseCommonPhraseOverlay();
            return;
        }

        CloseShortcutWheelOverlay();

        var target = CommonPhraseInserterForTest.CaptureTarget();
        if (target == null)
        {
            CloseCommonPhraseOverlay();
            AppLogger.Info($"Common phrase overlay skipped: no external foreground target (addr=0x{address:X12})", "MainViewModel");
            return;
        }

        var dev = KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == address) ?? MappingVm.SelectedDevice;
        var model = dev?.ModelType;
        var buttons = CommonPhraseStore.GetButtons(model);
        if (buttons.Count == 0)
        {
            CloseCommonPhraseOverlay();
            return;
        }

        _commonPhraseTarget = target;
        _commonPhraseRouting.Open(source, buttons);
        _isCommonPhraseOverlayOpen = true;
        RequestToggleCommonPhraseOverlay?.Invoke(model, _commonPhraseStore);
    }

    public void CloseCommonPhraseOverlay()
    {
        if (!_isCommonPhraseOverlayOpen) return;
        _commonPhraseTarget = null;
        _isCommonPhraseOverlayOpen = false;
        _commonPhraseRouting.Close();
        RequestCloseCommonPhraseOverlay?.Invoke();
    }

    private void CloseAllOverlays()
    {
        CloseCommonPhraseOverlay();
        CloseShortcutWheelOverlay();
    }

    internal void ToggleShortcutWheelOverlay(ulong address)
    {
        string source = GetPhraseRoutingSource(address);
        if (_wheelSession?.Address == address)
        {
            CloseShortcutWheelOverlay();
            return;
        }

        CloseCommonPhraseOverlay();

        var target = CommonPhraseInserterForTest.CaptureTarget();
        if (target == null)
        {
            CloseShortcutWheelOverlay();
            AppLogger.Info($"Shortcut wheel overlay skipped: no external foreground target (addr=0x{address:X12})", "MainViewModel");
            return;
        }

        var dev = KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == address);
        if (dev == null)
        {
            CloseShortcutWheelOverlay();
            return;
        }
        var buttons = ShortcutWheel.Buttons(dev.ModelType);
        if (buttons.Count == 0)
        {
            CloseShortcutWheelOverlay();
            return;
        }

        _commonPhraseTarget = target;
        var session = new WheelSession(address, dev.Id, dev.ModelType, dev.WheelActions);
        var labels = BuildShortcutWheelLabels(session);
        _commonPhraseRouting.Open(source, buttons);
        _wheelSession = session;
        RequestToggleShortcutWheelOverlay?.Invoke(dev.ModelType, labels);
    }

    public void CloseShortcutWheelOverlay()
    {
        if (_wheelSession == null) return;
        _commonPhraseTarget = null;
        _wheelSession = null;
        _commonPhraseRouting.Close();
        RequestCloseShortcutWheelOverlay?.Invoke();
    }

    private IReadOnlyDictionary<RemoteButton, string> BuildShortcutWheelLabels(WheelSession session)
    {
        var labels = new Dictionary<RemoteButton, string>();
        foreach (var (button, action) in session.Actions)
        {
            labels[button] = ShortcutWheel.FormatLabel(
                button,
                action,
                ResolveCustomApplicationDisplayName,
                session.Model,
                _configService.Current.VoiceInputModes);
        }
        return labels;
    }

    private string? ResolveCustomApplicationDisplayName(string? profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return null;
        return _configService.Current.CustomApplications
            .FirstOrDefault(a => string.Equals(a.Id, profileId, StringComparison.Ordinal))
            ?.DisplayName;
    }

    internal void ExecuteShortcutWheelButton(RemoteButton button)
    {
        if (_wheelSession is { } session) ExecuteShortcutWheelButton(session.Address, button);
    }

    internal void ExecuteShortcutWheelButton(ulong address, RemoteButton button)
    {
        if (_wheelSession is not { } session || session.Address != address) return;
        var target = _commonPhraseTarget;
        CloseShortcutWheelOverlay();
        if (!session.Actions.TryGetValue(button, out var action) ||
            action.Action == ButtonAction.Disabled || !ShortcutWheel.Allows(action.Action)) return;

        // Foreground notifications are queued. Validate at dispatch time even for mouse clicks.
        var device = KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == address);
        if (device == null || device.Id != session.DeviceId || device.ModelType != session.Model ||
            !action.Equals(device.GetWheelAction(button)) ||
            target == null || !CommonPhraseInserterForTest.IsTargetActive(target))
        {
            AppLogger.Info($"Shortcut wheel selection cancelled: device, action or target changed, button={button}, addr=0x{address:X12}", "MainViewModel");
            return;
        }
        if (_executeMappingOverride != null)
            _executeMappingOverride(action);
        else
            ExecuteButtonAction(address, button, action);
    }

    public void InsertCommonPhrase(RemoteButton button)
    {
        var target = _commonPhraseTarget;
        var phrase = _commonPhraseStore.GetPhrase(button);
        CloseCommonPhraseOverlay();
        if (target == null || !CommonPhraseInserterForTest.IsTargetActive(target))
        {
            AppLogger.Info($"Common phrase insertion cancelled: foreground target changed before inserting {button}", "MainViewModel");
            return;
        }

        if (phrase != null && !string.IsNullOrEmpty(phrase.InsertionText))
        {
            bool inserted = CommonPhraseInserterForTest.InsertText(phrase.InsertionText, target);
            string phraseActionName = AppLocalization.Get("Feedback_CommonPhrase_Action");
            if (inserted)
                ActionFeedbackCenter.RecordSuccess("common_phrase", phraseActionName);
            else
                ActionFeedbackCenter.RecordFailure("common_phrase", phraseActionName, AppLocalization.Get("Feedback_CommonPhrase_Failed"));
        }
    }

    [RelayCommand]
    public void Navigate(string pageName)
    {
        if (ActivePageName == "Mapping" && pageName != "Mapping")
        {
            if (!MappingVm.MayLeaveForm()) return;
            MappingVm.CloseEditor();
        }
        ActivePageName = pageName;
        if (string.Equals(pageName, "Integrations", StringComparison.Ordinal))
        {
            IntegrationsVm.RefreshVoiceModeShortcuts();
        }
    }

    private static int GetSidebarStatePriority(RemoteConnectionDisplayState state) => state switch
    {
        RemoteConnectionDisplayState.Connected => 5,
        RemoteConnectionDisplayState.Connecting => 4,
        RemoteConnectionDisplayState.ConnectionFailed => 3,
        RemoteConnectionDisplayState.WaitingForWake => 2,
        RemoteConnectionDisplayState.Sleeping => 1,
        _ => 0
    };

    private (bool AnyConnected, IReadOnlyCollection<ulong> ConnectedAddresses) UpdateConnectedDeviceName(bool connected, string name)
    {
        bool anyConnected = _bluetoothManager.IsConnected;
        IsConnected = anyConnected;
        var connectedAddresses = _bluetoothManager.ConnectedDeviceAddresses;
        if (!anyConnected)
        {
            var aggregate = RemoteConnectionDisplayState.Disconnected;
            foreach (var dev in KnownRemotes())
            {
                var state = _bluetoothManager.GetDeviceConnectionState(dev.BluetoothAddress);
                if (state == RemoteConnectionDisplayState.Connected) continue;
                if (GetSidebarStatePriority(state) > GetSidebarStatePriority(aggregate))
                {
                    aggregate = state;
                }
            }

            ConnectedDeviceName = aggregate switch
            {
                RemoteConnectionDisplayState.Connecting => AppLocalization.Get("Sidebar_Connecting"),
                RemoteConnectionDisplayState.ConnectionFailed => AppLocalization.Get("Sidebar_ConnectionFailed"),
                RemoteConnectionDisplayState.WaitingForWake => AppLocalization.Get("Sidebar_WaitingForWake"),
                RemoteConnectionDisplayState.Sleeping => AppLocalization.Get("Sidebar_Sleeping"),
                _ => AppLocalization.Get("Sidebar_NoDevice")
            };
            SidebarConnectionDotColor = aggregate switch
            {
                RemoteConnectionDisplayState.Connecting => "#88CCFF",
                RemoteConnectionDisplayState.ConnectionFailed => "#FF6666",
                RemoteConnectionDisplayState.WaitingForWake or RemoteConnectionDisplayState.Sleeping => "#FFAA33",
                _ => "#888888"
            };
        }
        else
        {
            SidebarConnectionDotColor = "#00CC66";
            if (connectedAddresses.Count > 1)
            {
                ConnectedDeviceName = AppLocalization.Format("Sidebar_MultiDevices", connectedAddresses.Count);
            }
            else
            {
                ulong activeAddr = connectedAddresses.FirstOrDefault();
                var activeDev = activeAddr != 0 ? KnownRemotes().FirstOrDefault(d => d.BluetoothAddress == activeAddr) : null;
                ConnectedDeviceName = !string.IsNullOrEmpty(activeDev?.DisplayName) ? activeDev.DisplayName :
                    (!string.IsNullOrEmpty(_bluetoothManager.ConnectedDeviceName) ? _bluetoothManager.ConnectedDeviceName :
                    (connected && !string.IsNullOrEmpty(name) ? name : AppLocalization.Get("Sidebar_ConnectedFallback")));
            }
        }
        return (anyConnected, connectedAddresses);
    }

    public void Dispose()
    {
        _disposed = true;
        CancelPendingShortcutSequence();
        CancellationTokenSource? arrivalCts;
        lock (_deviceArrivalLock)
        {
            arrivalCts = _deviceArrivalDebounceCts;
            _deviceArrivalDebounceCts = null;
            _pendingDeviceArrivals.Clear();
        }
        if (arrivalCts != null)
        {
            try { arrivalCts.Cancel(); } catch { }
            try { arrivalCts.Dispose(); } catch { }
        }
        foreach (ulong addr in _hidReaderGenerations.Keys.ToArray())
        {
            BumpHidReaderGeneration(addr);
        }
        _hidReaderLookupsInFlight.Clear();
        StopAllDirectPassthrough();
        AppLocalization.LanguageChanged -= OnAppLocalizationChanged;
        _configService.SaveFailureChanged -= OnSettingsSaveFailureChanged;
        _bluetoothManager.ConnectionStatusChanged -= OnConnectionStatusChanged;
        _bluetoothManager.ConnectionDisplayStateChanged -= OnConnectionDisplayStateChanged;
        _bluetoothManager.AudioLevelChanged -= OnAudioLevelChanged;
        _bluetoothManager.VoiceSessionStarted -= OnVoiceSessionStarted;
        _bluetoothManager.VoiceSessionEnded -= OnVoiceSessionEnded;
        _bluetoothManager.VoiceButtonPressed -= OnVoiceButtonPressed;
        _bluetoothManager.AudioOutputFailed -= OnAudioOutputFailed;
        _bluetoothManager.VoiceAudioInactivityTimedOut -= OnVoiceAudioInactivityTimedOut;
        _bluetoothManager.GattButtonEvent -= OnGattButtonEvent;
        _rawInputReceiver.ButtonEvent -= OnRawButtonEvent;
        _rawInputReceiver.PhysicalVoiceKeyStateChanged -= OnRawVoiceKeyStateChanged;
        foreach (var reader in _hidReaders.Values) reader.Dispose();
        _hidReaders.Clear();
        DisposeWudfTapReceivers();

        CancelPendingVoiceModeChange();
        ReleaseHeldVoiceShortcut();
        CloseAllOverlays();
        IntegrationsVm.Dispose();
        _usbKeyboardDriver.Dispose();
        ClearObservedButtonSources();
        ResetGestures();
        GeneralVm.PreferencesChanged -= OnGeneralPreferencesChanged;
        AppIntegrationVm.SettingsChanged -= OnAppIntegrationSettingsChanged;
        AppIntegrationVm.Dispose();
        SettingsVm.PreferencesChanged -= OnSettingsPreferencesChanged;
        AboutVm.CancelPendingUpdate();
        AboutVm.ResetUpdateCheck();
        AboutVm.PreferencesChanged -= OnAboutPreferencesChanged;
        if (_activeOnboardingVm != null)
        {
            _activeOnboardingVm.PropertyChanged -= OnOnboardingPropertyChanged;
            _activeOnboardingVm.UsbKeyboardDriver = null;
            _activeOnboardingVm = null;
        }
        GeneralVm.Dispose();
        DevicesVm.DevicesChanged -= OnDevicesChanged;
        MappingVm.MappingsChanged -= OnMappingsChanged;
        DevicesVm.Dispose();
        _rawInputReceiver.Dispose();
        FlushChannelSave();
    }

    private void OnGeneralPreferencesChanged()
    {
        SettingsVm.SyncFromConfig();
        SyncActionFeedbackVisibility();
    }

    private void OnSettingsPreferencesChanged()
    {
        GeneralVm.SyncFromConfig();
        AboutVm.SyncFromConfig();
        SyncActionFeedbackVisibility();
    }

    private void SyncActionFeedbackVisibility()
    {
        if (_configService.Current.HideAllActionFeedback)
        {
            ActionFeedbackCenter.Dismiss();
        }
        else if (_configService.Current.HideSuccessActionFeedback)
        {
            ActionFeedbackCenter.DismissIfSuccess();
        }
    }

    private void OnAboutPreferencesChanged() => SettingsVm.SyncFromConfig();

    internal void ReleaseVoiceKeysOnCrash()
    {
        try { ReleaseHeldVoiceShortcut(); } catch { }
    }
}
