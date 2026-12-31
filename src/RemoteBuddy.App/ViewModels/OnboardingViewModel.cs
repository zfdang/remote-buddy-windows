// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.InputTools;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Protocols;
using RemoteBuddy.Core.Remotes;
using RemoteBuddy.Platform.Windows.Audio;
using RemoteBuddy.Platform.Windows.Bluetooth;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.ViewModels;

public enum WizardMode
{
    Full,
    DeviceOnly,
    Integration
}

public enum WizardStep
{
    DriverCheck,
    DeviceConnect,
    ButtonTest,
    AudioTest,
    ImeConfig,
    TranscriptionVerify,
    Complete
}

public sealed record WizardStepIndicatorViewModel(
    int Number,
    string Label,
    bool IsCurrent,
    bool IsCompleted,
    bool IsLast)
{
    public string BadgeText => IsCompleted ? "✓" : Number.ToString();
}

public sealed record PairingGuideModelItemViewModel(
    RemoteModelType ModelType,
    string ShortName,
    string DisplayName,
    string IllustrationPath,
    string PairingInstruction,
    string CapabilityBadge,
    bool IsBasicVoice,
    bool IsSelected);

public sealed record VoiceShortcutOption(string Label, string Value, bool IsCustom = false);

public sealed record VoiceToolPresetItemViewModel(
    TargetInputTool Tool,
    string ToolKey,
    string Label,
    bool IsSelected,
    string Summary = "",
    string ModeBadge = "",
    bool RequiresUsbKeyboard = false,
    string UsbKeyboardBadge = "")
{
    public override string ToString() => Label;
}

public sealed record InputToolSetupStepViewModel(
    int Number,
    string Title,
    string Body,
    string HighlightBadge = "")
{
    public override string ToString() => $"{Number}. {Title}";
}

public partial class OnboardingViewModel : ObservableObject, IDisposable
{
    public static string IntegrationSettingsTitle => AppLocalization.Get("Integrations_SettingsTitle");
    public static string VoiceTriggerModeLabel => AppLocalization.Get("Integrations_TriggerModeLabel");
    public static string VoiceShortcutLabel => AppLocalization.Get("Integrations_ShortcutLabel");
    public static string HoldShortcutLabel => AppLocalization.Get("Integrations_HoldShortcut");
    public static string TapShortcutLabel => AppLocalization.Get("Integrations_TapShortcut");

    public static string MicrophoneSetup => AppLocalization.Get("Integrations_MicSetup");

    public ObservableCollection<VoiceToolPresetItemViewModel> AvailableInputTools { get; } = [];
    public ObservableCollection<VoiceToolPresetItemViewModel> StandardInputTools { get; } = [];
    public ObservableCollection<VoiceToolPresetItemViewModel> FullWidthInputTools { get; } = [];

    public static IReadOnlyList<VoiceShortcutOption> VoiceShortcutOptions =>
    [
        new(AppLocalization.Get("Onboarding_ShortcutOpt_RAlt"), "RAlt"),
        new(AppLocalization.Get("Onboarding_ShortcutOpt_RAltSpace"), "RAlt+Space"),
        new(AppLocalization.Get("Onboarding_ShortcutOpt_CtrlF5"), "Ctrl+F5"),
        new(AppLocalization.Get("Onboarding_ShortcutOpt_WinH"), "Win+H"),
        new(AppLocalization.Get("Onboarding_ShortcutOpt_CtrlAltV"), "Ctrl+Alt+V"),
        new(AppLocalization.Get("Onboarding_ShortcutOpt_CtrlWin"), "Ctrl+Win"),
        new(AppLocalization.Get("Onboarding_ShortcutOpt_RCtrl"), "RCtrl"),
        new(AppLocalization.Get("Onboarding_ShortcutOpt_RShift"), "RShift"),
        new(AppLocalization.Get("Onboarding_ShortcutOpt_LAlt"), "LAlt"),
        new("F1", "F1"),
        new("F2", "F2"),
        new("Alt+Space", "Alt+Space"),
        new("Ctrl+Shift+V", "Ctrl+Shift+V"),
        new(AppLocalization.Get("Onboarding_ShortcutOpt_Custom"), string.Empty, true)
    ];

    public IReadOnlyList<VoiceShortcutOption> AvailableVoiceShortcutOptions => VoiceShortcutOptions;

    public string AppLanguage
    {
        get => AppLocalization.NormalizeLanguageCode(_config.Current.Language);
        set
        {
            string normalized = AppLocalization.NormalizeLanguageCode(value);
            if (string.Equals(normalized, AppLanguage, StringComparison.Ordinal))
                return;
            _config.Update(cfg => cfg.Language = normalized);
            AppLocalization.SetLanguage(normalized);
            OnPropertyChanged();
        }
    }

    private readonly ConfigService _config;
    private readonly IBluetoothManager _bt;

    private readonly WizardStep[] _activeSteps;

    private readonly Action<RemoteDevice> _onDeviceDiscovered;
    private readonly Action<ulong, bool, string> _onConnectionChanged;
    private readonly Action<ulong, float> _onAudioLevelChanged;
    private readonly Action<ulong> _onVoiceSessionEnded;
    private readonly Action<ulong> _onVoiceSessionStarted;

    public WizardMode Mode { get; }

    public WizardStep CurrentWizardStep => _activeSteps[Math.Clamp(CurrentStep - 1, 0, _activeSteps.Length - 1)];

    public string WindowTitle => Mode switch
    {
        WizardMode.DeviceOnly => AppLocalization.Get("Onboarding_Title_DeviceOnly"),
        WizardMode.Integration => AppLocalization.Get("Onboarding_Title_Integration"),
        _ => AppLocalization.Get("Onboarding_Title_Full")
    };

    public string StepProgressText => AppLocalization.Format("Onboarding_Progress", CurrentStep, TotalSteps);

    public IReadOnlyList<WizardStepIndicatorViewModel> StepItems { get; private set; } = [];

    public double StepProgressFraction => TotalSteps <= 0 ? 0 : (double)CurrentStep / TotalSteps;

    public bool ShowFooterLanguageSelector => Mode == WizardMode.Full && CurrentStep == 1;

    public bool ShowPreviousButton => !ShowFooterLanguageSelector;

    public ObservableCollection<PairingGuideModelItemViewModel> PairingGuideModels { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedPairingGuide))]
    private RemoteModelType _selectedPairingGuideModel = RemoteModelType.GoogleG9N9N;

    public PairingGuideModelItemViewModel? SelectedPairingGuide =>
        PairingGuideModels.FirstOrDefault(m => m.ModelType == SelectedPairingGuideModel) ??
        PairingGuideModels.FirstOrDefault();

    partial void OnSelectedPairingGuideModelChanged(RemoteModelType value) => RefreshPairingGuideModels();

    [RelayCommand]
    private void SelectPairingGuideModel(RemoteModelType modelType) => SelectedPairingGuideModel = modelType;

    private static readonly (RemoteModelType Model, string ShortKey, string PairKey, bool IsBasicVoice)[] PairingGuideSpecs =
    [
        (RemoteModelType.GoogleG9N9N, "Onboarding_Step3_ModelShort_G9N9N", "Onboarding_Step3_PairG9N9N", false),
        (RemoteModelType.G10SProBT, "Onboarding_Step3_ModelShort_G10S", "Onboarding_Step3_PairG10S", false),
        (RemoteModelType.XiaomiRC003, "Onboarding_Step3_ModelShort_Xiaomi", "Onboarding_Step3_PairXiaomi", false),
        (RemoteModelType.OnnVoiceRemote, "Onboarding_Step3_ModelShort_Onn", "Onboarding_Step3_PairOnn", true),
        (RemoteModelType.T1Remote, "Onboarding_Step3_ModelShort_T1", "Onboarding_Step3_PairT1", false),
        (RemoteModelType.GoogleGY3LE, "Onboarding_Step3_ModelShort_GY3LE", "Onboarding_Step3_PairGY3LE", false)
    ];

    private void SyncPairingGuideModelFromDevice(RemoteDevice? value)
    {
        if (value == null || value.ModelType == RemoteModelType.Unknown) return;
        var guideModel = value.ModelType switch
        {
            RemoteModelType.XiaomiRC001 => RemoteModelType.XiaomiRC003,
            RemoteModelType.GoogleZTKAIR57 => RemoteModelType.GoogleG9N9N,
            _ => value.ModelType
        };
        if (PairingGuideSpecs.Any(s => s.Model == guideModel))
        {
            SelectedPairingGuideModel = guideModel;
        }
    }

    private void RefreshPairingGuideModels()
    {
        string voiceAndButtonsBadge = AppLocalization.Get("Onboarding_Step3_Cap_VoiceAndButtons");
        string basicVoiceBadge = AppLocalization.Get("Onboarding_Step3_Cap_BasicVoice");

        PairingGuideModels.Clear();
        foreach (var (model, shortKey, pairKey, isBasicVoice) in PairingGuideSpecs)
        {
            var def = RemoteCatalog.Get(model);
            PairingGuideModels.Add(new PairingGuideModelItemViewModel(
                ModelType: model,
                ShortName: AppLocalization.Get(shortKey),
                DisplayName: def.GetDisplayName(),
                IllustrationPath: def.IllustrationResourcePath,
                PairingInstruction: AppLocalization.Get(pairKey),
                CapabilityBadge: isBasicVoice ? basicVoiceBadge : voiceAndButtonsBadge,
                IsBasicVoice: isBasicVoice,
                IsSelected: model == SelectedPairingGuideModel));
        }

        OnPropertyChanged(nameof(SelectedPairingGuide));
    }

    private void RebuildStepItems()
    {
        var items = new WizardStepIndicatorViewModel[_activeSteps.Length];
        int currentIndex = Math.Clamp(CurrentStep - 1, 0, _activeSteps.Length - 1);
        for (int i = 0; i < _activeSteps.Length; i++)
        {
            string labelKey = _activeSteps[i] switch
            {
                WizardStep.DriverCheck => "Onboarding_Stepper_DriverCheck",
                WizardStep.DeviceConnect => "Onboarding_Stepper_DeviceConnect",
                WizardStep.ButtonTest => "Onboarding_Stepper_ButtonTest",
                WizardStep.AudioTest => "Onboarding_Stepper_AudioTest",
                WizardStep.ImeConfig => "Onboarding_Stepper_ImeConfig",
                WizardStep.TranscriptionVerify => "Onboarding_Stepper_TranscriptionVerify",
                _ => "Onboarding_Stepper_Complete"
            };
            items[i] = new WizardStepIndicatorViewModel(
                Number: i + 1,
                Label: AppLocalization.Get(labelKey),
                IsCurrent: i == currentIndex,
                IsCompleted: i < currentIndex,
                IsLast: i == _activeSteps.Length - 1);
        }
        StepItems = items;
        OnPropertyChanged(nameof(StepItems));
        OnPropertyChanged(nameof(StepProgressFraction));
    }

    public bool IsCompleted { get; private set; } = false;

    public string CompleteSummaryTitle => Mode switch
    {
        WizardMode.DeviceOnly => AppLocalization.Get("Onboarding_Complete_Device"),
        WizardMode.Integration => AppLocalization.Get("Onboarding_Complete_Integration"),
        _ => AppLocalization.Get("Onboarding_Complete_Full")
    };

    public string CompleteSummaryDescription => Mode switch
    {
        WizardMode.DeviceOnly => SelectedDevice != null
            ? AppLocalization.Format("Onboarding_CompleteDesc_DeviceNamed", CompletionRemoteDisplayName)
            : AppLocalization.Get("Onboarding_CompleteDesc_Device"),
        WizardMode.Integration => AppLocalization.Format(
            "Onboarding_CompleteDesc_Integration",
            GetToolDisplayName(SelectedTool),
            ShortcutText,
            IsHoldToTalk ? HoldShortcutLabel : TapShortcutLabel),
        _ => AppLocalization.Get("Onboarding_CompleteDesc_Full")
    };

    public bool HasCompletionRemote => Mode != WizardMode.Integration && SelectedDevice != null;

    public string CompletionRemoteModelName => SelectedDevice?.ModelDisplayName ?? string.Empty;

    public bool HasCompletionVoiceMode => Mode != WizardMode.DeviceOnly;

    public string CompletionVoiceModeAlias => _pendingVoiceModeName;

    public string CompletionVoiceModeDefaultName => VoiceInputMode.DefaultName(SelectedTool, ShortcutText);

    public string CompletionVoiceModeDisplayName =>
        RemoteDeviceNamePolicy.NormalizeAlias(_pendingVoiceModeName) ?? CompletionVoiceModeDefaultName;

    public bool ShowFullWizardReplaceVoiceModeNotice =>
        Mode == WizardMode.Full &&
        TargetVoiceModeIndex == VoiceInputModes.Limit - 1 &&
        _config.Current.VoiceInputModes.Entries.Count >= VoiceInputModes.Limit;

    public string FullWizardReplaceVoiceModeNoticeText =>
        ShowFullWizardReplaceVoiceModeNotice
            ? AppLocalization.Format(
                "Onboarding_Complete_ReplaceLastVoiceModeNotice",
                VoiceInputModes.Limit,
                _config.Current.VoiceInputModes.Entries[VoiceInputModes.Limit - 1].DisplayName)
            : string.Empty;

    public string EditCompletionVoiceModeNameAccessibilityName =>
        AppLocalization.Get("VoiceMode_EditName");

    public int? TargetVoiceModeIndex { get; private set; }

    public bool UpdateVoiceModeName(string? rawName)
    {
        string? normalized = RemoteDeviceNamePolicy.NormalizeAlias(rawName);
        if (string.Equals(normalized, CompletionVoiceModeDefaultName, StringComparison.Ordinal))
        {
            normalized = null;
        }
        string next = normalized ?? string.Empty;
        if (string.Equals(_pendingVoiceModeName, next, StringComparison.Ordinal))
        {
            return false;
        }

        _pendingVoiceModeName = next;
        NotifyCompletionVoiceModeChanged();
        return true;
    }

    private void NotifyCompletionVoiceModeChanged()
    {
        OnPropertyChanged(nameof(HasCompletionVoiceMode));
        OnPropertyChanged(nameof(CompletionVoiceModeAlias));
        OnPropertyChanged(nameof(CompletionVoiceModeDefaultName));
        OnPropertyChanged(nameof(CompletionVoiceModeDisplayName));
        OnPropertyChanged(nameof(EditCompletionVoiceModeNameAccessibilityName));
        OnPropertyChanged(nameof(ShowFullWizardReplaceVoiceModeNotice));
        OnPropertyChanged(nameof(FullWizardReplaceVoiceModeNoticeText));
    }

    public string CompletionRemoteAlias => _pendingSelectedDeviceAlias;

    public bool HasCompletionRemoteAlias => !string.IsNullOrEmpty(_pendingSelectedDeviceAlias);

    public string CompletionRemoteDefaultName => SelectedDevice?.DefaultDisplayName ?? string.Empty;

    public string CompletionRemoteDisplayName => SelectedDevice == null
        ? string.Empty
        : RemoteDeviceNamePolicy.PreferredDisplayName(_pendingSelectedDeviceAlias, SelectedDevice.Name, SelectedDevice.ModelDisplayName);

    public string EditCompletionRemoteAliasAccessibilityName =>
        AppLocalization.Format("RemoteAlias_EditForDevice", CompletionRemoteDisplayName);

    public bool UpdateSelectedDeviceAlias(string? rawAlias)
    {
        if (SelectedDevice == null) return false;
        string normalized = RemoteDeviceNamePolicy.NormalizeAlias(rawAlias) ?? string.Empty;
        if (string.Equals(_pendingSelectedDeviceAlias, normalized, StringComparison.Ordinal))
        {
            return false;
        }

        _pendingSelectedDeviceAlias = normalized;
        NotifyCompletionRemoteAliasChanged();
        if (_connectionStatusState is ConnectionStatusState.Connecting
            or ConnectionStatusState.ReadyNamed
            or ConnectionStatusState.NotReadyNamed
            or ConnectionStatusState.ConnectFailed
            or ConnectionStatusState.ConnectException)
        {
            _connectionStatusDeviceName = CompletionRemoteDisplayName;
            UpdateConnectionStatusText();
        }
        return true;
    }

    private void NotifyCompletionRemoteAliasChanged()
    {
        OnPropertyChanged(nameof(HasCompletionRemote));
        OnPropertyChanged(nameof(CompletionRemoteModelName));
        OnPropertyChanged(nameof(CompletionRemoteAlias));
        OnPropertyChanged(nameof(HasCompletionRemoteAlias));
        OnPropertyChanged(nameof(CompletionRemoteDefaultName));
        OnPropertyChanged(nameof(CompletionRemoteDisplayName));
        OnPropertyChanged(nameof(EditCompletionRemoteAliasAccessibilityName));
        OnPropertyChanged(nameof(CompleteSummaryDescription));
    }

    private string ResolveSavedAlias(RemoteDevice? device)
    {
        if (device == null) return string.Empty;
        if (RemoteDeviceNamePolicy.NormalizeAlias(device.CustomName) is { } own)
        {
            return own;
        }

        var saved = _config.Current.Devices.FirstOrDefault(d => d.MatchesPhysicalDevice(device));
        return RemoteDeviceNamePolicy.NormalizeAlias(saved?.CustomName) ?? string.Empty;
    }

    private static string GetToolDisplayName(TargetInputTool tool) =>
        VoiceInputToolCatalog.Get(tool).GetCardTitle();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SkipOrdinaryButtonTestCommand))]
    [NotifyPropertyChangedFor(nameof(ShowButtonTestAdminHint))]
    private int _currentStep = 1;

    [ObservableProperty]
    private int _totalSteps = 7;

    [ObservableProperty]
    private string _stepTitle = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DriverStatusMessage))]
    [NotifyPropertyChangedFor(nameof(CanInstallCable))]
    [NotifyPropertyChangedFor(nameof(IsVbCableReady))]
    [NotifyPropertyChangedFor(nameof(HighlightDriverRefreshButton))]
    [NotifyPropertyChangedFor(nameof(DriverCheckVbCableBadgeText))]
    [NotifyPropertyChangedFor(nameof(DriverCheckVbCableBadgeColor))]
    [NotifyPropertyChangedFor(nameof(DriverCheckVbCableBadgeBgColor))]
    [NotifyPropertyChangedFor(nameof(DriverCheckVbCableBadgeBorderColor))]
    [NotifyPropertyChangedFor(nameof(DriverCheckVbCableDescription))]
    [NotifyPropertyChangedFor(nameof(CanProceedToNextStep))]
    [NotifyPropertyChangedFor(nameof(ShowIntegrationDriverAlert))]
    [NotifyPropertyChangedFor(nameof(ShowIntegrationDriverFixUsbButton))]
    [NotifyPropertyChangedFor(nameof(ShowIntegrationDriverInstallCableButton))]
    [NotifyPropertyChangedFor(nameof(IntegrationDriverAlertMessage))]
    [NotifyCanExecuteChangedFor(nameof(InstallCableCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestCableLoopbackCommand))]
    private DriverReadinessStatus _driverStatus = DriverReadinessStatus.NotInstalled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DriverStatusMessage))]
    [NotifyPropertyChangedFor(nameof(IsVbCableReady))]
    [NotifyPropertyChangedFor(nameof(HighlightDriverRefreshButton))]
    [NotifyPropertyChangedFor(nameof(DriverCheckVbCableBadgeText))]
    [NotifyPropertyChangedFor(nameof(DriverCheckVbCableBadgeColor))]
    [NotifyPropertyChangedFor(nameof(DriverCheckVbCableBadgeBgColor))]
    [NotifyPropertyChangedFor(nameof(DriverCheckVbCableBadgeBorderColor))]
    [NotifyPropertyChangedFor(nameof(DriverCheckVbCableDescription))]
    [NotifyPropertyChangedFor(nameof(CanProceedToNextStep))]
    [NotifyPropertyChangedFor(nameof(ShowIntegrationDriverAlert))]
    [NotifyPropertyChangedFor(nameof(ShowIntegrationDriverFixUsbButton))]
    [NotifyPropertyChangedFor(nameof(ShowIntegrationDriverInstallCableButton))]
    [NotifyPropertyChangedFor(nameof(IntegrationDriverAlertMessage))]
    [NotifyCanExecuteChangedFor(nameof(TestCableLoopbackCommand))]
    private CableOutputReadiness _cableOutputStatus = CableOutputReadiness.Unknown;

    [ObservableProperty]
    private string _cableInstallMessage = string.Empty;

    [ObservableProperty]
    private string _cableLoopbackMessage = string.Empty;

    public bool CanInstallCable => DriverStatus == DriverReadinessStatus.NotInstalled;

    public string DriverStatusMessage => DriverStatus switch
    {
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Disabled =>
            AppLocalization.Get("Onboarding_Driver_OutputDisabled"),
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Missing =>
            AppLocalization.Get("Onboarding_Driver_OutputMissing"),
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Active =>
            AppLocalization.Get("Onboarding_Driver_Ready"),
        DriverReadinessStatus.Ready => AppLocalization.Get("Onboarding_Driver_OutputUnknown"),
        DriverReadinessStatus.NotInstalled => AppLocalization.Get("Onboarding_Driver_NotInstalled"),
        DriverReadinessStatus.Disabled => AppLocalization.Get("Onboarding_Driver_Disabled"),
        DriverReadinessStatus.RebootRequired => AppLocalization.Get("Onboarding_Driver_RebootRequired"),
        _ => AppLocalization.Get("Onboarding_Driver_Error")
    };

    public bool HighlightDriverRefreshButton => !IsVbCableReady && !CanInstallCable;

    public string DriverCheckVbCableBadgeText => DriverStatus switch
    {
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Active =>
            AppLocalization.Get("Env_Badge_Ready"),
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Disabled =>
            AppLocalization.Get("Env_Badge_OutputDisabled"),
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Missing =>
            AppLocalization.Get("Env_Badge_OutputMissing"),
        DriverReadinessStatus.Ready => AppLocalization.Get("General_Perm_Pending"),
        DriverReadinessStatus.NotInstalled => AppLocalization.Get("Env_Badge_NotInstalled"),
        DriverReadinessStatus.Disabled => AppLocalization.Get("Env_Badge_Disabled"),
        DriverReadinessStatus.RebootRequired => AppLocalization.Get("Env_Badge_RebootRequired"),
        _ => AppLocalization.Get("Env_Badge_InitFailed")
    };

    public string DriverCheckVbCableBadgeColor => IsVbCableReady
        ? "#44FF88"
        : DriverStatus is DriverReadinessStatus.Ready or DriverReadinessStatus.Disabled or DriverReadinessStatus.RebootRequired
            ? "#FFB347"
            : "#FF6666";

    public string DriverCheckVbCableBadgeBgColor => IsVbCableReady
        ? "#1C3827"
        : DriverStatus is DriverReadinessStatus.Ready or DriverReadinessStatus.Disabled or DriverReadinessStatus.RebootRequired
            ? "#3D2E18"
            : "#3D1818";

    public string DriverCheckVbCableBadgeBorderColor => IsVbCableReady
        ? "#2D6A42"
        : DriverStatus is DriverReadinessStatus.Ready or DriverReadinessStatus.Disabled or DriverReadinessStatus.RebootRequired
            ? "#8A5A1A"
            : "#8A2D2D";

    public string DriverCheckVbCableDescription => DriverStatus switch
    {
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Disabled =>
            AppLocalization.Get("Env_Driver_Desc_OutputDisabled"),
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Missing =>
            AppLocalization.Get("Env_Driver_Desc_OutputMissing"),
        DriverReadinessStatus.Ready when CableOutputStatus == CableOutputReadiness.Active =>
            AppLocalization.Get("Env_Driver_Desc_Ready"),
        DriverReadinessStatus.Ready => AppLocalization.Get("Onboarding_Driver_OutputUnknown"),
        DriverReadinessStatus.NotInstalled => AppLocalization.Get("Env_Driver_Desc_NotInstalled"),
        DriverReadinessStatus.Disabled => AppLocalization.Get("Env_Driver_Desc_Disabled"),
        DriverReadinessStatus.RebootRequired => AppLocalization.Get("Env_Driver_Desc_RebootRequired"),
        _ => AppLocalization.Get("Env_Driver_Desc_Error")
    };

    private enum ConnectionStatusState
    {
        Default,
        DeviceOnlyInit,
        ReadyInit,
        Connecting,
        ReadyNamed,
        NotReadyNamed,
        ConnectFailed,
        ConnectException
    }

    private ConnectionStatusState _connectionStatusState = ConnectionStatusState.Default;
    private string? _connectionStatusDeviceName;
    private string _pendingSelectedDeviceAlias = string.Empty;
    private string _pendingVoiceModeName = string.Empty;
    private RemoteButton? _lastPressedRemoteButton;
    private bool _voiceDetectedBeforeButtonTest;
    private bool _truncatedActivityDetected;

    [ObservableProperty]
    private bool _isScanning = false;

    [ObservableProperty]
    private ObservableCollection<RemoteDevice> _discoveredDevices = new();

    [ObservableProperty]
    private RemoteDevice? _selectedDevice;

    public string SelectedDeviceIllustrationPath =>
        SelectedDevice is { ModelType: not RemoteModelType.Unknown } d
            ? RemoteCatalog.Get(d.ModelType).IllustrationResourcePath
            : string.Empty;

    public bool HasSelectedDeviceIllustration => !string.IsNullOrEmpty(SelectedDeviceIllustrationPath);

    public string AudioTestVoicePressHint => VerificationVoicePressHint;

    private void ApplySelectedDeviceModelEffects(RemoteDevice? value)
    {
        SyncPairingGuideModelFromDevice(value);
        OnPropertyChanged(nameof(VerificationVoicePressHint));
        OnPropertyChanged(nameof(AudioTestVoicePressHint));
        OnPropertyChanged(nameof(SelectedDeviceIllustrationPath));
        OnPropertyChanged(nameof(HasSelectedDeviceIllustration));
    }

    partial void OnSelectedDeviceChanged(RemoteDevice? value)
    {
        _pendingSelectedDeviceAlias = ResolveSavedAlias(value);
        ApplySelectedDeviceModelEffects(value);
        NotifyCompletionRemoteAliasChanged();
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SkipOrdinaryButtonTestCommand))]
    [NotifyPropertyChangedFor(nameof(CanProceedToNextStep))]
    private bool _isDeviceConnected = false;

    [ObservableProperty]
    private string _deviceConnectionStatus = AppLocalization.Get("Onboarding_Status_Default");

    [ObservableProperty]
    private string _lastPressedButtonName = AppLocalization.Get("Onboarding_Button_Waiting");

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SkipOrdinaryButtonTestCommand))]
    [NotifyPropertyChangedFor(nameof(ShowButtonTestAdminHint))]
    [NotifyPropertyChangedFor(nameof(CanProceedToNextStep))]
    private bool _hasButtonTested = false;

    private EnvironmentViewModel? _environmentVm;

    internal EnvironmentViewModel? EnvironmentVm
    {
        get => _environmentVm;
        set
        {
            if (ReferenceEquals(_environmentVm, value)) return;
            if (_environmentVm != null) _environmentVm.PropertyChanged -= OnEnvironmentPropertyChanged;
            _environmentVm = value;
            if (_environmentVm != null) _environmentVm.PropertyChanged += OnEnvironmentPropertyChanged;
            NotifyAdminStatusChanged();
        }
    }

    private void OnEnvironmentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EnvironmentViewModel.WudfStatusBadgeText)
            or nameof(EnvironmentViewModel.WudfInjectionNeedsAttention)
            or nameof(EnvironmentViewModel.WudfStatusBadgeColor)
            or nameof(EnvironmentViewModel.WudfStatusBadgeBgColor)
            or nameof(EnvironmentViewModel.WudfStatusBadgeBorderColor)
            or nameof(EnvironmentViewModel.WudfAssetGuidanceText)
            or nameof(EnvironmentViewModel.HasWudfAssetGuidance)
            or nameof(EnvironmentViewModel.IsAdministrator))
        {
            NotifyAdminStatusChanged();
        }
    }

    internal Func<bool> IsAdministratorCheck { get; set; } = BluetoothAdapterHelper.IsAdministrator;
    internal Func<bool> IsWudfTapSupportedCheck { get; set; } =
        () => OperatingSystem.IsWindows() && FridaGadgetAssets.IsSupportedArchitecture(RuntimeInformation.ProcessArchitecture);
    internal Action? RestartAsAdministratorRequested { get; set; }

    public bool IsAdministrator => IsAdministratorCheck();

    public bool IsDriverCheckAdminReady =>
        IsAdministrator && (EnvironmentVm == null || !EnvironmentVm.WudfInjectionNeedsAttention);

    public bool ShowDriverCheckAdminRestart => !IsAdministrator;

    public string DriverCheckAdminBadgeText =>
        !IsAdministrator
            ? AppLocalization.Get("Env_Admin_Badge_User")
            : EnvironmentVm?.WudfInjectionNeedsAttention == true
                ? EnvironmentVm.WudfStatusBadgeText
                : AppLocalization.Get("Env_Badge_Ready");

    public string DriverCheckAdminBadgeColor =>
        !IsAdministrator
            ? "#FFB347"
            : EnvironmentVm?.WudfInjectionNeedsAttention == true
                ? EnvironmentVm.WudfStatusBadgeColor
                : "#44FF88";

    public string DriverCheckAdminBadgeBgColor =>
        !IsAdministrator
            ? "#3D2E18"
            : EnvironmentVm?.WudfInjectionNeedsAttention == true
                ? EnvironmentVm.WudfStatusBadgeBgColor
                : "#1C3827";

    public string DriverCheckAdminBadgeBorderColor =>
        !IsAdministrator
            ? "#8A5A1A"
            : EnvironmentVm?.WudfInjectionNeedsAttention == true
                ? EnvironmentVm.WudfStatusBadgeBorderColor
                : "#2D6A42";

    public string DriverCheckAdminDescription =>
        AppLocalization.Get(IsAdministrator ? "Onboarding_Step2_AdminReadyDesc" : "Onboarding_Step2_AdminNeededDesc");

    public string DriverCheckFridaStatusText
    {
        get
        {
            string status;
            if (!IsWudfTapSupportedCheck())
            {
                status = AppLocalization.Get("Env_Wudf_Badge_UnsupportedArch");
            }
            else if (EnvironmentVm != null)
            {
                status = EnvironmentVm.HasWudfAssetGuidance
                    ? $"{EnvironmentVm.WudfStatusBadgeText} · {EnvironmentVm.WudfAssetGuidanceText}"
                    : EnvironmentVm.WudfStatusBadgeText;
            }
            else
            {
                status = AppLocalization.Get(IsAdministrator ? "Onboarding_Step2_FridaUnknown" : "Env_Wudf_Badge_NeedAdmin");
            }
            return AppLocalization.Format("Onboarding_Step2_FridaStatusFmt", status);
        }
    }

    public bool ShowButtonTestAdminHint =>
        CurrentWizardStep == WizardStep.ButtonTest &&
        IsWudfTapSupportedCheck() &&
        !IsAdministratorCheck() &&
        !HasButtonTested;

    internal void NotifyAdminStatusChanged()
    {
        OnPropertyChanged(nameof(ShowButtonTestAdminHint));
        OnPropertyChanged(nameof(IsAdministrator));
        OnPropertyChanged(nameof(IsDriverCheckAdminReady));
        OnPropertyChanged(nameof(ShowDriverCheckAdminRestart));
        OnPropertyChanged(nameof(DriverCheckAdminBadgeText));
        OnPropertyChanged(nameof(DriverCheckAdminBadgeColor));
        OnPropertyChanged(nameof(DriverCheckAdminBadgeBgColor));
        OnPropertyChanged(nameof(DriverCheckAdminBadgeBorderColor));
        OnPropertyChanged(nameof(DriverCheckAdminDescription));
        OnPropertyChanged(nameof(DriverCheckFridaStatusText));
    }

    [RelayCommand]
    private void RestartAsAdministrator() => RestartAsAdministratorRequested?.Invoke();

    [RelayCommand]
    private void RestartAsAdministratorFromButtonTest() => RestartAsAdministratorRequested?.Invoke();

    [ObservableProperty]
    private string _truncationWarningMessage = string.Empty;

    public Visibility TruncationWarningVisibility => string.IsNullOrEmpty(TruncationWarningMessage) ? Visibility.Collapsed : Visibility.Visible;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRestartBluetooth))]
    private bool _isRestartingBluetooth = false;

    public bool CanRestartBluetooth => !IsRestartingBluetooth;

    [ObservableProperty]
    private string _restartBluetoothStatusText = string.Empty;

    public Visibility RestartBluetoothStatusVisibility => string.IsNullOrEmpty(RestartBluetoothStatusText) ? Visibility.Collapsed : Visibility.Visible;

    public bool IsTestingChromecast => SelectedDevice is { } device &&
        (device.IsG9N9N || G9N9NProtocol.IsCandidate(device.Name));

    public void NotifyTruncatedPacketDetected()
    {
        if (CurrentWizardStep != WizardStep.ButtonTest || !IsDeviceConnected ||
            !IsTestingChromecast || HasButtonTested || TruncationWarningMessage.Length > 0) return;

        _truncatedActivityDetected = true;
        _voiceDetectedBeforeButtonTest = false;
        UpdateLastPressedButtonName();
        TruncationWarningMessage = AppLocalization.Get("Onboarding_Button_TruncatedWarning");
        OnPropertyChanged(nameof(TruncationWarningVisibility));
    }

    [RelayCommand]
    public async Task RestartBluetoothAdapterAsync()
    {
        if (IsRestartingBluetooth) return;

        IsRestartingBluetooth = true;
        RestartBluetoothStatusText = AppLocalization.Get("Onboarding_BtRestarting");
        OnPropertyChanged(nameof(RestartBluetoothStatusVisibility));

        try
        {
            var (success, msg) = await BluetoothAdapterHelper.RestartBluetoothAdapterAsync();
            RestartBluetoothStatusText = msg;
            OnPropertyChanged(nameof(RestartBluetoothStatusVisibility));
        }
        catch (Exception ex)
        {
            RestartBluetoothStatusText = AppLocalization.Format("Onboarding_BtRestartException", ex.Message);
            OnPropertyChanged(nameof(RestartBluetoothStatusVisibility));
        }
        finally
        {
            IsRestartingBluetooth = false;
        }
    }

    [RelayCommand]
    public void OpenDeviceManager() => BluetoothAdapterHelper.OpenDeviceManager();

    [ObservableProperty]
    private float _liveAudioLevel = 0f;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanProceedToNextStep))]
    private bool _hasAudioTested = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InputToolSetupInstructions))]
    [NotifyPropertyChangedFor(nameof(ShowShortcutEditor))]
    [NotifyPropertyChangedFor(nameof(TranscriptionInstructions))]
    [NotifyPropertyChangedFor(nameof(CanConfirmExternalTranscription))]
    [NotifyPropertyChangedFor(nameof(ExternalConfirmLabel))]
    [NotifyPropertyChangedFor(nameof(UsesUsbKeyboard))]
    [NotifyPropertyChangedFor(nameof(SelectedToolDisplayName))]
    [NotifyPropertyChangedFor(nameof(CanChangeTriggerMode))]
    [NotifyPropertyChangedFor(nameof(IsTriggerModeIncompatible))]
    [NotifyPropertyChangedFor(nameof(ShowFixedTriggerModeInfo))]
    [NotifyPropertyChangedFor(nameof(FixedTriggerModeText))]
    [NotifyPropertyChangedFor(nameof(TriggerModeConflictMessage))]
    [NotifyPropertyChangedFor(nameof(FixTriggerModeButtonText))]
    [NotifyPropertyChangedFor(nameof(SetupHeadingText))]
    [NotifyPropertyChangedFor(nameof(SetupStepItems))]
    [NotifyPropertyChangedFor(nameof(VerificationConfigSummary))]
    [NotifyPropertyChangedFor(nameof(CompletionVoiceModeDefaultName))]
    [NotifyPropertyChangedFor(nameof(CompletionVoiceModeDisplayName))]
    [NotifyPropertyChangedFor(nameof(CanProceedToNextStep))]
    private TargetInputTool _selectedTool;

    public string SelectedToolDisplayName => VoiceInputToolCatalog.Get(SelectedTool).GetDisplayName();

    public string EffectiveShortcutDisplay => string.IsNullOrWhiteSpace(ShortcutText)
        ? AppLocalization.Get("Common_Unconfigured")
        : ShortcutText.Trim();

    public string CurrentTriggerModeDisplay => TriggerMode == VoiceTriggerMode.HoldToTalk
        ? HoldShortcutLabel
        : TapShortcutLabel;

    public bool CanChangeTriggerMode =>
        VoiceInputToolCatalog.Get(SelectedTool).SupportsBothTriggerModes;

    public bool IsTriggerModeIncompatible =>
        !VoiceInputToolCatalog.Get(SelectedTool).SupportsTriggerMode(TriggerMode);

    public bool ShowFixedTriggerModeInfo =>
        !CanChangeTriggerMode && !IsTriggerModeIncompatible;

    public string FixedTriggerModeText => AppLocalization.Format(
        "Onboarding_Step6_FixedModeFmt",
        VoiceInputToolCatalog.Get(SelectedTool).DefaultTriggerMode == VoiceTriggerMode.HoldToTalk
            ? HoldShortcutLabel
            : TapShortcutLabel);

    public string TriggerModeConflictMessage => VoiceInputToolCatalog.Get(SelectedTool).DefaultTriggerMode == VoiceTriggerMode.HoldToTalk
        ? AppLocalization.Format("Integrations_ModeConflict_HoldRequired", SelectedToolDisplayName)
        : AppLocalization.Format("Integrations_ModeConflict_TapRequired", SelectedToolDisplayName);

    public string FixTriggerModeButtonText => AppLocalization.Format(
        "Onboarding_Step6_FixModeBtnFmt",
        VoiceInputToolCatalog.Get(SelectedTool).DefaultTriggerMode == VoiceTriggerMode.HoldToTalk
            ? HoldShortcutLabel
            : TapShortcutLabel);

    public string SetupHeadingText => AppLocalization.Format(
        "Onboarding_Step6_SetupHeadingFmt",
        SelectedToolDisplayName);

    public string CurrentShortcutSummaryText => AppLocalization.Format(
        "Onboarding_Step6_CurrentShortcutFmt",
        EffectiveShortcutDisplay);

    public IReadOnlyList<InputToolSetupStepViewModel> SetupStepItems
    {
        get
        {
            var steps = VoiceInputToolCatalog.Get(SelectedTool).BuildSetupSteps(TriggerMode);
            return
            [
                new(1, AppLocalization.Get("Onboarding_Step6_StepTitle_Mode"), steps.ModeInstruction),
                new(2, AppLocalization.Get("Onboarding_Step6_StepTitle_Shortcut"), steps.ShortcutInstruction, EffectiveShortcutDisplay),
                new(3, AppLocalization.Get("Onboarding_Step6_StepTitle_Global"), steps.GlobalInstruction),
                new(4, AppLocalization.Get("Onboarding_Step6_StepTitle_Mic"), steps.MicrophoneInstruction)
            ];
        }
    }

    public string InputToolSetupInstructions =>
        VoiceInputToolCatalog.Get(SelectedTool).FormatSetupInstructions(TriggerMode);

    partial void OnSelectedToolChanged(TargetInputTool value)
    {
        ConfirmExternalTranscription = false;
        RefreshInputToolPresets();
    }

    private void RefreshInputToolPresets()
    {
        AvailableInputTools.Clear();
        StandardInputTools.Clear();
        FullWidthInputTools.Clear();
        string holdBadge = AppLocalization.Get("Integrations_Badge_Hold");
        string tapBadge = AppLocalization.Get("Integrations_Badge_Tap");
        string usbBadge = AppLocalization.Get("Integrations_Badge_UsbKeyboard");
        foreach (var definition in VoiceInputToolCatalog.All)
        {
            bool usesUsb = definition.Transport == VoiceShortcutTransport.UsbIpKeyboard;
            var item = new VoiceToolPresetItemViewModel(
                definition.Tool,
                definition.Tool.ToString(),
                definition.GetPresetButtonLabel(),
                definition.Tool == SelectedTool,
                definition.GetCardSummary(),
                definition.DefaultTriggerMode == VoiceTriggerMode.HoldToTalk ? holdBadge : tapBadge,
                usesUsb,
                usesUsb ? usbBadge : string.Empty);
            AvailableInputTools.Add(item);
            if (definition.IsFullWidthCard)
                FullWidthInputTools.Add(item);
            else
                StandardInputTools.Add(item);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHoldToTalk))]
    [NotifyPropertyChangedFor(nameof(IsClickToToggle))]
    [NotifyPropertyChangedFor(nameof(InputToolSetupInstructions))]
    [NotifyPropertyChangedFor(nameof(CurrentTriggerModeDisplay))]
    [NotifyPropertyChangedFor(nameof(IsTriggerModeIncompatible))]
    [NotifyPropertyChangedFor(nameof(ShowFixedTriggerModeInfo))]
    [NotifyPropertyChangedFor(nameof(TriggerModeConflictMessage))]
    [NotifyPropertyChangedFor(nameof(SetupStepItems))]
    [NotifyPropertyChangedFor(nameof(VerificationConfigSummary))]
    [NotifyPropertyChangedFor(nameof(CanProceedToNextStep))]
    private VoiceTriggerMode _triggerMode;

    public bool IsHoldToTalk
    {
        get => TriggerMode == VoiceTriggerMode.HoldToTalk;
        set => TriggerMode = value ? VoiceTriggerMode.HoldToTalk : VoiceTriggerMode.ClickToToggle;
    }

    public bool IsClickToToggle
    {
        get => TriggerMode == VoiceTriggerMode.ClickToToggle;
        set => TriggerMode = value ? VoiceTriggerMode.ClickToToggle : VoiceTriggerMode.HoldToTalk;
    }

    partial void OnTriggerModeChanged(VoiceTriggerMode oldValue, VoiceTriggerMode newValue)
    {
        var definition = VoiceInputToolCatalog.Get(SelectedTool);
        string oldDefault = definition.GetDefaultShortcut(oldValue);
        string newDefault = definition.GetDefaultShortcut(newValue);
        if (!string.Equals(oldDefault, newDefault, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(ShortcutText?.Trim(), oldDefault, StringComparison.OrdinalIgnoreCase))
        {
            ShortcutText = newDefault;
            SyncShortcutOptionFromText(ShortcutText);
        }
    }

    public string TranscriptionInstructions
    {
        get
        {
            if (VoiceInputToolCatalog.Get(SelectedTool).UsesCustomTranscriptionInstructions)
            {
                string shortcut = string.IsNullOrWhiteSpace(ShortcutText)
                    ? AppLocalization.Get("Onboarding_Trans_ConfiguredFallback")
                    : ShortcutText;
                return AppLocalization.Format("Onboarding_Trans_Custom", shortcut);
            }

            return AppLocalization.Get("Onboarding_Trans_Default");
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TranscriptionInstructions))]
    [NotifyPropertyChangedFor(nameof(EffectiveShortcutDisplay))]
    [NotifyPropertyChangedFor(nameof(CurrentShortcutSummaryText))]
    [NotifyPropertyChangedFor(nameof(SetupStepItems))]
    [NotifyPropertyChangedFor(nameof(VerificationConfigSummary))]
    [NotifyPropertyChangedFor(nameof(CompletionVoiceModeDefaultName))]
    [NotifyPropertyChangedFor(nameof(CompletionVoiceModeDisplayName))]
    [NotifyPropertyChangedFor(nameof(CanProceedToNextStep))]
    private string _shortcutText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustomShortcutSelected))]
    [NotifyPropertyChangedFor(nameof(ShowShortcutEditor))]
    private VoiceShortcutOption? _selectedShortcutOption;

    public bool IsCustomShortcutSelected => SelectedShortcutOption?.IsCustom == true;

    public bool ShowShortcutEditor =>
        IsCustomShortcutSelected || VoiceInputToolCatalog.Get(SelectedTool).AlwaysShowShortcutEditor;

    private bool _syncingShortcutSelection;

    partial void OnSelectedShortcutOptionChanged(VoiceShortcutOption? value)
    {
        if (_syncingShortcutSelection) return;

        if (value is { IsCustom: false })
        {
            _syncingShortcutSelection = true;
            try
            {
                ShortcutText = value.Value;
                ValidationError = string.Empty;
            }
            finally
            {
                _syncingShortcutSelection = false;
            }
        }
        else
        {
            ValidationError = string.Empty;
        }
    }

    private void SyncShortcutOptionFromText(string? shortcut)
    {
        _syncingShortcutSelection = true;
        try
        {
            string normalized = shortcut?.Trim() ?? string.Empty;
            var match = VoiceShortcutOptions.FirstOrDefault(opt =>
                !opt.IsCustom &&
                string.Equals(opt.Value, normalized, StringComparison.OrdinalIgnoreCase));
            SelectedShortcutOption = match ?? VoiceShortcutOptions.First(opt => opt.IsCustom);
        }
        finally
        {
            _syncingShortcutSelection = false;
        }
    }

    [ObservableProperty]
    private string _transcriptionTestText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanProceedToNextStep))]
    private bool _isTranscriptionVerified = false;

    public bool CanConfirmExternalTranscription =>
        VoiceInputToolCatalog.Get(SelectedTool).AllowExternalTranscriptionConfirmation;
    public string ExternalConfirmLabel =>
        AppLocalization.Get(VoiceInputToolCatalog.Get(SelectedTool).ExternalTranscriptionConfirmationLabelKey);
    public bool CanSkipSetup => Mode == WizardMode.Full && !_config.Current.HasCompletedOnboarding;
    public bool UsesUsbKeyboard => InputToolConfig.UsesUsbIp(SelectedTool);
    public string VoiceVerificationReadiness => CableOutputStatus != CableOutputReadiness.Active ||
        DriverStatus != DriverReadinessStatus.Ready ? DriverStatusMessage : string.Empty;

    [ObservableProperty]
    private UsbKeyboardDriverViewModel? _usbKeyboardDriver;

    partial void OnUsbKeyboardDriverChanged(UsbKeyboardDriverViewModel? oldValue, UsbKeyboardDriverViewModel? newValue)
    {
        if (oldValue != null) oldValue.PropertyChanged -= OnUsbKeyboardDriverPropertyChanged;
        if (newValue != null) newValue.PropertyChanged += OnUsbKeyboardDriverPropertyChanged;
        NotifyIntegrationDriverAlertChanged();
    }

    private void OnUsbKeyboardDriverPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(UsbKeyboardDriverViewModel.IsReady)
            or nameof(UsbKeyboardDriverViewModel.NeedsAttention)
            or nameof(UsbKeyboardDriverViewModel.NeedsElevation)
            or nameof(UsbKeyboardDriverViewModel.StatusMessage)
            or nameof(UsbKeyboardDriverViewModel.RetryLabel))
        {
            NotifyIntegrationDriverAlertChanged();
        }
    }

    public bool IsVbCableReady =>
        DriverStatus == DriverReadinessStatus.Ready && CableOutputStatus == CableOutputReadiness.Active;

    public bool IsUsbKeyboardNotReady => UsbKeyboardDriver is { NeedsAttention: true };

    public bool ShowIntegrationDriverAlert =>
        Mode == WizardMode.Integration && (!IsVbCableReady || IsUsbKeyboardNotReady);

    public bool ShowIntegrationDriverFixUsbButton =>
        ShowIntegrationDriverAlert && UsbKeyboardDriver is { NeedsAttention: true };

    public bool ShowIntegrationDriverInstallCableButton =>
        ShowIntegrationDriverAlert && CanInstallCable;

    public string IntegrationDriverAlertMessage
    {
        get
        {
            if (!IsVbCableReady && IsUsbKeyboardNotReady)
                return string.Join("\n", DriverStatusMessage, UsbKeyboardDriver!.StatusMessage);
            if (!IsVbCableReady)
                return DriverStatusMessage;
            if (IsUsbKeyboardNotReady)
                return UsbKeyboardDriver!.StatusMessage;
            return string.Empty;
        }
    }

    private void NotifyIntegrationDriverAlertChanged()
    {
        OnPropertyChanged(nameof(IsVbCableReady));
        OnPropertyChanged(nameof(IsUsbKeyboardNotReady));
        OnPropertyChanged(nameof(ShowIntegrationDriverAlert));
        OnPropertyChanged(nameof(ShowIntegrationDriverFixUsbButton));
        OnPropertyChanged(nameof(ShowIntegrationDriverInstallCableButton));
        OnPropertyChanged(nameof(IntegrationDriverAlertMessage));
        OnPropertyChanged(nameof(CanProceedToNextStep));
    }

    [ObservableProperty]
    private bool _confirmExternalTranscription;

    partial void OnConfirmExternalTranscriptionChanged(bool value)
    {
        IsTranscriptionVerified = false;
        NotifyVerificationChecklistChanged();
    }

    public string VerificationConfigSummary => AppLocalization.Format(
        "Onboarding_Step7_ConfigSummaryFmt",
        SelectedToolDisplayName,
        EffectiveShortcutDisplay,
        CurrentTriggerModeDisplay);

    public string VerificationVoicePressHint
    {
        get
        {
            var device = SelectedDevice ?? _config.Current.Devices.FirstOrDefault(d => d.Id == _config.Current.SelectedDeviceId);
            if (device != null && (device.IsOnn || device.IsG10SProBT || device.IsT1))
            {
                return AppLocalization.Get("Onboarding_Step7_PressCue_TapToggle");
            }
            bool isSmartToggle = device != null &&
                RemoteCatalog.Get(device.ModelType).Capabilities.SupportsSmartToggleVoiceMode &&
                device.VoiceButtonMode == G9N9NVoiceButtonMode.SmartToggle;
            return AppLocalization.Get(isSmartToggle
                ? "Onboarding_Step7_PressCue_SmartToggle"
                : "Onboarding_Step7_PressCue_Hold");
        }
    }

    public bool IsShortcutCheckPassed => _verificationShortcutSent || _verificationSessionHadShortcut;
    public bool IsAudioCheckPassed => _verificationAudioReceived || _verificationSessionHadAudio;
    public bool IsTranscriptCheckPassed =>
        _hasTranscriptionTextChangedThisRound ||
        (CanConfirmExternalTranscription && ConfirmExternalTranscription && IsShortcutCheckPassed && IsAudioCheckPassed);
    public bool ShowNoTranscriptTroubleshootHint =>
        _hasVoiceTranscriptionSessionOccurred &&
        _verificationSessionHadShortcut &&
        _verificationSessionHadAudio &&
        !_hasTranscriptionTextChangedThisRound &&
        !ConfirmExternalTranscription;

    private void NotifyVerificationChecklistChanged()
    {
        OnPropertyChanged(nameof(IsShortcutCheckPassed));
        OnPropertyChanged(nameof(IsAudioCheckPassed));
        OnPropertyChanged(nameof(IsTranscriptCheckPassed));
        OnPropertyChanged(nameof(ShowNoTranscriptTroubleshootHint));
        OnPropertyChanged(nameof(CanProceedToNextStep));
    }

    [ObservableProperty]
    private string _validationError = string.Empty;

    private bool _hasVoiceTranscriptionSessionOccurred = false;
    private bool _hasTranscriptionTextChangedThisRound = false;
    private bool _verificationTrialActive;
    private ulong _verificationTrialDeviceAddress;
    private bool _loggedVerificationAudio;
    private bool _verificationAudioReceived;
    private bool _verificationSessionHadAudio;
    private bool _verificationShortcutSent;
    private bool _verificationSessionHadShortcut;
    private string? _lastShortcutDispatchError;

    internal void BeginTranscriptionTrial()
    {
        if (CurrentWizardStep != WizardStep.TranscriptionVerify || _verificationTrialActive) return;

        _verificationTrialActive = true;
        _hasVoiceTranscriptionSessionOccurred = false;
        _verificationShortcutSent = false;
        _verificationAudioReceived = false;
        _loggedVerificationAudio = false;
        _verificationSessionHadShortcut = false;
        _verificationSessionHadAudio = false;
        _lastShortcutDispatchError = null;
        TranscriptionTestText = string.Empty;
        _hasTranscriptionTextChangedThisRound = false;
        IsTranscriptionVerified = false;
        ValidationError = string.Empty;
        NotifyVerificationChecklistChanged();
    }

    internal void RecordVoiceShortcutDispatch(bool succeeded, string? failureReason = null)
    {
        if (CurrentWizardStep != WizardStep.TranscriptionVerify || !_verificationTrialActive) return;

        AppLogger.Info($"Transcription verification shortcut: addr=0x{SelectedDevice?.BluetoothAddress ?? 0:X12}, dispatched={succeeded}", "OnboardingViewModel");
        _verificationShortcutSent = succeeded;
        _hasVoiceTranscriptionSessionOccurred = false;
        if (succeeded)
        {
            _lastShortcutDispatchError = null;
            ValidationError = string.Empty;
        }
        else
        {
            _hasTranscriptionTextChangedThisRound = false;
            IsTranscriptionVerified = false;
            _lastShortcutDispatchError = string.IsNullOrWhiteSpace(failureReason)
                ? AppLocalization.Get("Onboarding_Err_ShortcutSendFailed")
                : failureReason;
            ValidationError = _lastShortcutDispatchError;
        }
        NotifyVerificationChecklistChanged();
    }

    private void ResetTranscriptionVerificationState(bool clearText)
    {
        if (clearText)
        {
            TranscriptionTestText = string.Empty;
        }
        _hasVoiceTranscriptionSessionOccurred = false;
        _hasTranscriptionTextChangedThisRound = false;
        _loggedVerificationAudio = false;
        _verificationAudioReceived = false;
        _verificationTrialActive = false;
        _verificationTrialDeviceAddress = 0;
        _verificationSessionHadAudio = false;
        _verificationShortcutSent = false;
        _verificationSessionHadShortcut = false;
        _lastShortcutDispatchError = null;
        IsTranscriptionVerified = false;
        NotifyVerificationChecklistChanged();
    }

    internal InputToolConfig? ActiveVerificationInputTool =>
        CurrentWizardStep == WizardStep.TranscriptionVerify
            ? new InputToolConfig
            {
                Tool = SelectedTool,
                TriggerMode = TriggerMode,
                Shortcut = ShortcutText
            }
            : null;

    partial void OnTranscriptionTestTextChanged(string value)
    {
        if (CurrentWizardStep != WizardStep.TranscriptionVerify) return;
        bool hasActiveOrCompletedVoiceInput =
            (_verificationShortcutSent && _verificationAudioReceived) ||
            (_verificationSessionHadShortcut && _verificationSessionHadAudio);
        bool hasText = hasActiveOrCompletedVoiceInput && !string.IsNullOrWhiteSpace(value);
        IsTranscriptionVerified = false;
        if (_hasTranscriptionTextChangedThisRound != hasText)
            AppLogger.Info($"Transcription verification field: hasText={hasText}", "OnboardingViewModel");
        _hasTranscriptionTextChangedThisRound = hasText;
        NotifyVerificationChecklistChanged();
    }

    private bool IsSelectedDeviceReady() =>
        SelectedDevice is { BluetoothAddress: not 0 } selected &&
        _bt.IsDeviceReady(selected.BluetoothAddress);

    public event Action? RequestClose;

    public OnboardingViewModel(
        ConfigService config,
        IBluetoothManager bt,
        WizardMode mode = WizardMode.Full,
        int? voiceModeIndex = null)
    {
        _config = config;
        _bt = bt;
        Mode = mode;
        TargetVoiceModeIndex = mode switch
        {
            WizardMode.DeviceOnly => null,
            WizardMode.Full when voiceModeIndex == null =>
                Math.Min(_config.Current.VoiceInputModes.Entries.Count, VoiceInputModes.Limit - 1),
            _ => voiceModeIndex
        };

        void LoadInitialVoiceMode()
        {
            var modes = _config.Current.VoiceInputModes;
            if (Mode == WizardMode.Full)
            {
                var definition = VoiceInputToolCatalog.Get(TargetInputTool.WeChatInput);
                SelectedTool = definition.Tool;
                TriggerMode = definition.DefaultTriggerMode;
                ShortcutText = definition.DefaultShortcut;
                _pendingVoiceModeName = string.Empty;
            }
            else if (TargetVoiceModeIndex is { } idx && idx >= 0 && idx < modes.Entries.Count)
            {
                var entry = modes.Entries[idx];
                SelectedTool = entry.Tool;
                TriggerMode = entry.TriggerMode;
                ShortcutText = entry.Shortcut;
                _pendingVoiceModeName = entry.Name;
            }
            else if (TargetVoiceModeIndex is { } addIdx && addIdx == modes.Entries.Count && modes.CanAdd)
            {
                var definition = VoiceInputToolCatalog.Get(TargetInputTool.WeChatInput);
                SelectedTool = definition.Tool;
                TriggerMode = definition.DefaultTriggerMode;
                ShortcutText = definition.DefaultShortcut;
                _pendingVoiceModeName = string.Empty;
            }
            else if (modes.Active is { } active)
            {
                SelectedTool = active.Tool;
                TriggerMode = active.TriggerMode;
                ShortcutText = active.Shortcut;
                _pendingVoiceModeName = active.Name;
            }
            else
            {
                SelectedTool = _config.Current.InputTool.Tool;
                TriggerMode = _config.Current.InputTool.TriggerMode;
                ShortcutText = _config.Current.InputTool.Shortcut;
                _pendingVoiceModeName = string.Empty;
            }
            SyncShortcutOptionFromText(ShortcutText);
        }

        if (Mode == WizardMode.DeviceOnly)
        {
            _activeSteps =
            [
                WizardStep.DeviceConnect,
                WizardStep.ButtonTest,
                WizardStep.AudioTest,
                WizardStep.Complete
            ];
            SetConnectionStatus(ConnectionStatusState.DeviceOnlyInit);
        }
        else if (Mode == WizardMode.Integration)
        {
            _activeSteps =
            [
                WizardStep.ImeConfig,
                WizardStep.TranscriptionVerify,
                WizardStep.Complete
            ];
            LoadInitialVoiceMode();
        }
        else
        {
            _activeSteps =
            [
                WizardStep.DriverCheck,
                WizardStep.DeviceConnect,
                WizardStep.ButtonTest,
                WizardStep.AudioTest,
                WizardStep.ImeConfig,
                WizardStep.TranscriptionVerify,
                WizardStep.Complete
            ];
            LoadInitialVoiceMode();
        }

        TotalSteps = _activeSteps.Length;
        if (Mode == WizardMode.Full)
        {
            SelectedDevice = _config.Current.Devices.FirstOrDefault(d => d.Id == _config.Current.SelectedDeviceId);
            foreach (var device in _config.Current.Devices)
                DiscoveredDevices.Add(device);
            IsDeviceConnected = IsSelectedDeviceReady();
            if (IsDeviceConnected) SetConnectionStatus(ConnectionStatusState.ReadyInit);
        }

        _onDeviceDiscovered = (dev) =>
        {
            App.Current?.Dispatcher?.BeginInvoke(new Action(() =>
            {
                if (!DiscoveredDevices.Any(d => d.BluetoothAddress == dev.BluetoothAddress))
                {
                    if (string.IsNullOrWhiteSpace(dev.CustomName) &&
                        _config.Current.Devices.FirstOrDefault(d => d.MatchesPhysicalDevice(dev)) is { } saved &&
                        !string.IsNullOrWhiteSpace(saved.CustomName))
                    {
                        dev.CustomName = saved.CustomName;
                    }
                    DiscoveredDevices.Add(dev);
                }
            }));
        };

        _onConnectionChanged = (addr, connected, name) =>
        {
            void Update()
            {
                if (_isDisposed) return;
                if (Mode == WizardMode.Integration)
                {
                    if (connected) return;
                    // When a specific remote ran the verification trial, ignore disconnects from other remotes.
                    if (_verificationTrialDeviceAddress != 0 && addr != 0 && addr != _verificationTrialDeviceAddress)
                        return;
                    LiveAudioLevel = 0f;
                    HasAudioTested = false;
                    ResetTranscriptionVerificationState(clearText: false);
                    return;
                }
                if (SelectedDevice is not { BluetoothAddress: not 0 } device)
                {
                    IsDeviceConnected = false;
                    return;
                }
                if (addr != 0 && addr != device.BluetoothAddress) return;
                bool targetReady = _bt.IsDeviceReady(device.BluetoothAddress);
                IsDeviceConnected = targetReady;
                string statusDisplayName = !string.IsNullOrWhiteSpace(_pendingSelectedDeviceAlias)
                    ? _pendingSelectedDeviceAlias
                    : device.DisplayName;
                SetConnectionStatus(targetReady ? ConnectionStatusState.ReadyNamed : ConnectionStatusState.NotReadyNamed, statusDisplayName);
                if (!targetReady)
                {
                    HasButtonTested = false;
                    HasAudioTested = false;
                    LiveAudioLevel = 0f;
                    ResetTranscriptionVerificationState(clearText: false);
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

        _onAudioLevelChanged = (addr, level) =>
        {
            void Update()
            {
                if (_isDisposed) return;
                if (Mode != WizardMode.Integration)
                {
                    if (SelectedDevice is not { BluetoothAddress: not 0 } device ||
                        addr == 0 ||
                        addr != device.BluetoothAddress ||
                        !_bt.IsDeviceReady(device.BluetoothAddress))
                    {
                        return;
                    }
                }
                else if (_verificationTrialDeviceAddress != 0 && addr != 0 && addr != _verificationTrialDeviceAddress)
                {
                    return;
                }
                LiveAudioLevel = level;
                if (CurrentWizardStep == WizardStep.AudioTest && level > 0.05f)
                {
                    HasAudioTested = true;
                }
                if (CurrentWizardStep == WizardStep.TranscriptionVerify && _verificationTrialActive && level > 0.05f && !_loggedVerificationAudio)
                {
                    if (_verificationTrialDeviceAddress == 0 && addr != 0)
                        _verificationTrialDeviceAddress = addr;
                    _loggedVerificationAudio = true;
                    _verificationAudioReceived = true;
                    AppLogger.Info($"Transcription verification received audio signal: addr=0x{addr:X12}", "OnboardingViewModel");
                    NotifyVerificationChecklistChanged();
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

        _onVoiceSessionEnded = (addr) =>
        {
            void Update()
            {
                if (_isDisposed) return;
                if (Mode != WizardMode.Integration)
                {
                    if (SelectedDevice is not { BluetoothAddress: not 0 } device ||
                        addr == 0 ||
                        addr != device.BluetoothAddress)
                    {
                        return;
                    }
                }
                else if (_verificationTrialDeviceAddress != 0 && addr != 0 && addr != _verificationTrialDeviceAddress)
                {
                    return;
                }
                LiveAudioLevel = 0f;
                _loggedVerificationAudio = false;
                if (CurrentWizardStep == WizardStep.TranscriptionVerify && _verificationTrialActive &&
                    string.IsNullOrEmpty(_lastShortcutDispatchError))
                {
                    if (_verificationTrialDeviceAddress == 0 && addr != 0)
                        _verificationTrialDeviceAddress = addr;
                    _hasVoiceTranscriptionSessionOccurred = true;
                    _verificationSessionHadAudio = _verificationAudioReceived;
                    _verificationSessionHadShortcut = _verificationShortcutSent;
                    AppLogger.Info($"Transcription verification voice session ended: addr=0x{addr:X12}", "OnboardingViewModel");
                }
                _verificationTrialActive = false;
                _verificationAudioReceived = false;
                _verificationShortcutSent = false;
                NotifyVerificationChecklistChanged();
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

        _onVoiceSessionStarted = (addr) =>
        {
            void Update()
            {
                if (_isDisposed) return;
                if (Mode != WizardMode.Integration)
                {
                    if (SelectedDevice is not { BluetoothAddress: not 0 } device ||
                        addr == 0 ||
                        addr != device.BluetoothAddress)
                    {
                        return;
                    }
                }
                if (CurrentWizardStep == WizardStep.ButtonTest)
                {
                    NotifyButtonPressed(RemoteButton.Voice, addr);
                }
                else if (CurrentWizardStep == WizardStep.TranscriptionVerify)
                {
                    _verificationTrialDeviceAddress = addr;
                    BeginTranscriptionTrial();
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
        _bt.ConnectionStatusChanged += _onConnectionChanged;
        _bt.AudioLevelChanged += _onAudioLevelChanged;
        _bt.VoiceSessionEnded += _onVoiceSessionEnded;
        _bt.VoiceSessionStarted += _onVoiceSessionStarted;
        AppLocalization.LanguageChanged += OnAppLanguageChanged;

        RefreshDriverStatus();
        RefreshInputToolPresets();
        RefreshPairingGuideModels();
        UpdateStepMetadata();
    }

    private void OnAppLanguageChanged()
    {
        var dispatcher = App.Current?.Dispatcher;
        if (dispatcher != null && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() =>
            {
                if (!_isDisposed) RefreshLocalization();
            });
            return;
        }
        if (!_isDisposed) RefreshLocalization();
    }

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(AppLanguage));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(DriverStatusMessage));
        OnPropertyChanged(nameof(HighlightDriverRefreshButton));
        OnPropertyChanged(nameof(DriverCheckVbCableBadgeText));
        OnPropertyChanged(nameof(DriverCheckVbCableBadgeColor));
        OnPropertyChanged(nameof(DriverCheckVbCableBadgeBgColor));
        OnPropertyChanged(nameof(DriverCheckVbCableBadgeBorderColor));
        OnPropertyChanged(nameof(DriverCheckVbCableDescription));
        OnPropertyChanged(nameof(VoiceVerificationReadiness));
        OnPropertyChanged(nameof(InputToolSetupInstructions));
        OnPropertyChanged(nameof(TranscriptionInstructions));
        OnPropertyChanged(nameof(AvailableVoiceShortcutOptions));
        OnPropertyChanged(nameof(SelectedToolDisplayName));
        OnPropertyChanged(nameof(EffectiveShortcutDisplay));
        OnPropertyChanged(nameof(CurrentTriggerModeDisplay));
        OnPropertyChanged(nameof(FixedTriggerModeText));
        OnPropertyChanged(nameof(TriggerModeConflictMessage));
        OnPropertyChanged(nameof(FixTriggerModeButtonText));
        OnPropertyChanged(nameof(SetupHeadingText));
        OnPropertyChanged(nameof(CurrentShortcutSummaryText));
        OnPropertyChanged(nameof(SetupStepItems));
        OnPropertyChanged(nameof(VerificationConfigSummary));
        OnPropertyChanged(nameof(VerificationVoicePressHint));
        OnPropertyChanged(nameof(AudioTestVoicePressHint));
        OnPropertyChanged(nameof(ExternalConfirmLabel));
        RefreshInputToolPresets();
        RefreshPairingGuideModels();
        NotifyAdminStatusChanged();
        NotifyIntegrationDriverAlertChanged();
        SyncShortcutOptionFromText(ShortcutText);
        UpdateConnectionStatusText();
        UpdateLastPressedButtonName();
        if (TruncationWarningMessage.Length > 0)
            TruncationWarningMessage = AppLocalization.Get("Onboarding_Button_TruncatedWarning");
        foreach (var dev in DiscoveredDevices)
            dev.RefreshLocalization();
        NotifyCompletionRemoteAliasChanged();
        NotifyCompletionVoiceModeChanged();
        UpdateStepMetadata();
    }

    private void SetConnectionStatus(ConnectionStatusState state, string? deviceName = null)
    {
        _connectionStatusState = state;
        _connectionStatusDeviceName = deviceName;
        UpdateConnectionStatusText();
    }

    private void UpdateConnectionStatusText()
    {
        DeviceConnectionStatus = _connectionStatusState switch
        {
            ConnectionStatusState.DeviceOnlyInit => AppLocalization.Get("Onboarding_Status_DeviceOnlyInit"),
            ConnectionStatusState.ReadyInit => AppLocalization.Get("Onboarding_Status_ReadyInit"),
            ConnectionStatusState.Connecting => AppLocalization.Format("Onboarding_Status_Connecting", _connectionStatusDeviceName ?? string.Empty),
            ConnectionStatusState.ReadyNamed => AppLocalization.Format("Onboarding_Status_ReadyNamed", _connectionStatusDeviceName ?? string.Empty),
            ConnectionStatusState.NotReadyNamed => AppLocalization.Format("Onboarding_Status_NotReadyNamed", _connectionStatusDeviceName ?? string.Empty),
            ConnectionStatusState.ConnectFailed => AppLocalization.Format("Onboarding_Status_ConnectFailed", _connectionStatusDeviceName ?? string.Empty),
            ConnectionStatusState.ConnectException => AppLocalization.Format("Onboarding_Status_ConnectException", _connectionStatusDeviceName ?? string.Empty),
            _ => AppLocalization.Get("Onboarding_Status_Default")
        };
    }

    private void UpdateLastPressedButtonName()
    {
        if (_lastPressedRemoteButton is { } button)
            LastPressedButtonName = AppLocalization.Format("Onboarding_Button_Pressed", GetButtonFriendlyName(button));
        else if (_truncatedActivityDetected)
            LastPressedButtonName = AppLocalization.Get("Onboarding_Button_ActivityNoKeyCode");
        else if (_voiceDetectedBeforeButtonTest)
            LastPressedButtonName = AppLocalization.Get("Onboarding_Button_VoiceDetected");
        else
            LastPressedButtonName = AppLocalization.Get("Onboarding_Button_Waiting");
    }

    internal OnboardingElevationDraft CreateElevationDraft() =>
        new(Mode, CurrentWizardStep, SelectedTool, TriggerMode, ShortcutText, SelectedDevice, TargetVoiceModeIndex, _pendingVoiceModeName);

    internal void ResumeAfterElevation(OnboardingElevationDraft draft)
    {
        if (Mode != WizardMode.DeviceOnly)
        {
            TargetVoiceModeIndex = draft.VoiceModeIndex;
            _pendingVoiceModeName = draft.VoiceModeName ?? string.Empty;
            SelectedTool = draft.Tool;
            TriggerMode = draft.TriggerMode;
            ShortcutText = draft.Shortcut;
            SyncShortcutOptionFromText(ShortcutText);
            NotifyCompletionVoiceModeChanged();
        }
        if (draft.Device is { BluetoothAddress: not 0 } device)
        {
            var candidate = DiscoveredDevices.FirstOrDefault(item => item.BluetoothAddress == device.BluetoothAddress);
            if (candidate == null) DiscoveredDevices.Add(device);
            else DiscoveredDevices[DiscoveredDevices.IndexOf(candidate)] = device;
            _ = ConnectDeviceAsync(device);
        }
        int stepIndex = Array.IndexOf(_activeSteps, draft.Step);
        CurrentStep = stepIndex >= 0 ? stepIndex + 1 : 1;
        UpdateStepMetadata();
    }

    private bool _isDisposed = false;
    private int _connectAttemptId;
    private readonly HashSet<ulong> _attemptedDeviceAddresses = [];

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        TestCableLoopbackCommand.Cancel();

        if (IsScanning)
        {
            _bt.StopScanning();
            IsScanning = false;
        }
        _bt.DeviceDiscovered -= _onDeviceDiscovered;
        _bt.ConnectionStatusChanged -= _onConnectionChanged;
        _bt.AudioLevelChanged -= _onAudioLevelChanged;
        _bt.VoiceSessionEnded -= _onVoiceSessionEnded;
        _bt.VoiceSessionStarted -= _onVoiceSessionStarted;
        AppLocalization.LanguageChanged -= OnAppLanguageChanged;
        if (UsbKeyboardDriver != null) UsbKeyboardDriver.PropertyChanged -= OnUsbKeyboardDriverPropertyChanged;
        if (_environmentVm != null) _environmentVm.PropertyChanged -= OnEnvironmentPropertyChanged;

        if (!IsCompleted && Mode is WizardMode.Full or WizardMode.DeviceOnly)
        {
            foreach (ulong address in _attemptedDeviceAddresses)
            {
                if (_config.Current.Devices.All(d => d.BluetoothAddress != address))
                    _bt.RemoveDevice(address);
            }
            if (Mode == WizardMode.DeviceOnly && !string.IsNullOrEmpty(_config.Current.SelectedDeviceId))
            {
                var prevDev = _config.Current.Devices.FirstOrDefault(d => d.Id == _config.Current.SelectedDeviceId);
                if (prevDev != null && prevDev.BluetoothAddress != 0)
                {
                    _ = _bt.ConnectAsync(prevDev.BluetoothAddress);
                }
            }
        }
    }

    [RelayCommand]
    public void RefreshDriverStatus()
    {
        TestCableLoopbackCommand.Cancel();
        CableLoopbackMessage = string.Empty;
        DriverStatus = VirtualAudioAuditor.AuditCableInputDevice(forceRefresh: true);
        CableOutputStatus = VirtualAudioAuditor.GetCableOutputStatus();
        _environmentVm?.RefreshWudfTapAssetStatus();
        OnPropertyChanged(nameof(DriverStatusMessage));
        OnPropertyChanged(nameof(HighlightDriverRefreshButton));
        OnPropertyChanged(nameof(DriverCheckVbCableBadgeText));
        OnPropertyChanged(nameof(DriverCheckVbCableBadgeColor));
        OnPropertyChanged(nameof(DriverCheckVbCableBadgeBgColor));
        OnPropertyChanged(nameof(DriverCheckVbCableBadgeBorderColor));
        OnPropertyChanged(nameof(DriverCheckVbCableDescription));
        OnPropertyChanged(nameof(VoiceVerificationReadiness));
        NotifyAdminStatusChanged();
        NotifyIntegrationDriverAlertChanged();
        OnPropertyChanged(nameof(CanProceedToNextStep));
    }

    private bool CanTestCableLoopback() =>
        DriverStatus == DriverReadinessStatus.Ready && CableOutputStatus == CableOutputReadiness.Active;

    [RelayCommand(CanExecute = nameof(CanTestCableLoopback))]
    private async Task TestCableLoopbackAsync(CancellationToken cancellationToken)
    {
        CableLoopbackMessage = AppLocalization.Get("Onboarding_Loopback_Running");
        try
        {
            var result = await VbCableLoopbackProbe.RunAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            CableLoopbackMessage = result switch
            {
                CableLoopbackResult.Passed => AppLocalization.Get("Onboarding_Loopback_Passed"),
                CableLoopbackResult.NoSignal => AppLocalization.Get("Onboarding_Loopback_NoSignal"),
                CableLoopbackResult.EndpointUnavailable => AppLocalization.Get("Onboarding_Loopback_Unavailable"),
                CableLoopbackResult.VoiceBusy => AppLocalization.Get("Onboarding_Loopback_VoiceBusy"),
                _ => AppLocalization.Get("Onboarding_Loopback_Failed")
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    [RelayCommand(CanExecute = nameof(CanInstallCable))]
    private async Task InstallCableAsync()
    {
        CableInstallMessage = await VbCableInstaller.InstallAsync(new Progress<string>(message => CableInstallMessage = message));
        RefreshDriverStatus();
    }

    [RelayCommand]
    public void ToggleScan()
    {
        IsScanning = !IsScanning;
        if (IsScanning)
        {
            _bt.StartScanning();
            _ = _bt.DiscoverPairedRemotesAsync();
        }
        else
        {
            _bt.StopScanning();
        }
    }

    [RelayCommand]
    public async Task ConnectDeviceAsync(RemoteDevice? device)
    {
        if (device == null) return;
        int attemptId = Interlocked.Increment(ref _connectAttemptId);
        ValidationError = string.Empty;
        IsDeviceConnected = false;
        SelectedDevice = device;
        string displayName = CompletionRemoteDisplayName;
        SetConnectionStatus(ConnectionStatusState.Connecting, displayName);
        AppLogger.Info($"Wizard connect requested: '{device.Name}' (0x{device.BluetoothAddress:X12})", "OnboardingViewModel");
        if (device.BluetoothAddress != 0) _attemptedDeviceAddresses.Add(device.BluetoothAddress);
        try
        {
            _bt.SetDeviceVoiceSettings(device);
            bool ok = await _bt.ConnectAsync(device.BluetoothAddress);
            if (attemptId != Volatile.Read(ref _connectAttemptId) || _isDisposed) return;

            if (ok && device.BluetoothAddress != 0 && _bt.IsDeviceReady(device.BluetoothAddress))
            {
                device.IsConnected = true;
                device.ContainerId = _bt.GetDeviceContainerId(device.BluetoothAddress);
                device.ApplyHardwareModelRefinement(_bt.GetDeviceInformation(device.BluetoothAddress));
                ApplySelectedDeviceModelEffects(device);
                if (device.Mappings == null || device.Mappings.Count == 0)
                {
                    device.Mappings = RemoteDevice.CreateDefaultMappings(device.ModelType);
                }
                IsDeviceConnected = true;
                NotifyCompletionRemoteAliasChanged();
                SetConnectionStatus(ConnectionStatusState.ReadyNamed, CompletionRemoteDisplayName);
            }
            else
            {
                SetConnectionStatus(ConnectionStatusState.ConnectFailed, displayName);
                ValidationError = AppLocalization.Format("Onboarding_Status_ConnectError", displayName);
                AppLogger.Warn(
                    $"Wizard connection failed: name='{device.Name}', addr=0x{device.BluetoothAddress:X12}, state={_connectionStatusState}",
                    "OnboardingViewModel");
            }
        }
        catch (Exception ex)
        {
            if (attemptId != Volatile.Read(ref _connectAttemptId) || _isDisposed) return;
            AppLogger.Error($"Wizard connection exception for '{device.Name}' (0x{device.BluetoothAddress:X12})", ex, "OnboardingViewModel");
            SetConnectionStatus(ConnectionStatusState.ConnectException, displayName);
            ValidationError = AppLocalization.Format("Onboarding_Status_ConnectExceptionDetail", displayName, ex.Message);
        }
    }

    internal void NotifyButtonPressed(RemoteButton button, ulong sourceAddress)
    {
        if (CurrentWizardStep != WizardStep.ButtonTest || button == RemoteButton.None ||
            sourceAddress == 0 || SelectedDevice?.BluetoothAddress != sourceAddress) return;

        if (button == RemoteButton.Voice)
        {
            if (!HasButtonTested)
            {
                _voiceDetectedBeforeButtonTest = true;
                _truncatedActivityDetected = false;
                UpdateLastPressedButtonName();
            }
            return;
        }

        if (!IsDeviceConnected) return;

        _truncatedActivityDetected = false;
        _voiceDetectedBeforeButtonTest = false;
        _lastPressedRemoteButton = button;
        UpdateLastPressedButtonName();
        HasButtonTested = true;
        ValidationError = string.Empty;

        TruncationWarningMessage = string.Empty;
        RestartBluetoothStatusText = string.Empty;
        OnPropertyChanged(nameof(TruncationWarningVisibility));
        OnPropertyChanged(nameof(RestartBluetoothStatusVisibility));
    }

    private static string GetButtonFriendlyName(RemoteButton button) =>
        RemoteButtonMetadata.GetOnboardingFriendlyName(button);

    partial void OnCurrentStepChanged(int value)
    {
        if (CurrentWizardStep != WizardStep.DriverCheck && TestCableLoopbackCommand.IsRunning)
        {
            TestCableLoopbackCommand.Cancel();
            CableLoopbackMessage = string.Empty;
        }
        if (CurrentWizardStep == WizardStep.ButtonTest)
        {
            HasButtonTested = false;
            _lastPressedRemoteButton = null;
            _voiceDetectedBeforeButtonTest = false;
            _truncatedActivityDetected = false;
            UpdateLastPressedButtonName();
            TruncationWarningMessage = string.Empty;
            RestartBluetoothStatusText = string.Empty;
            OnPropertyChanged(nameof(TruncationWarningVisibility));
            OnPropertyChanged(nameof(RestartBluetoothStatusVisibility));
        }
        if (CurrentWizardStep == WizardStep.AudioTest)
        {
            HasAudioTested = false;
        }
        if (CurrentWizardStep == WizardStep.TranscriptionVerify)
        {
            AppLogger.Info($"Transcription verification entered: mode={Mode}, addr=0x{SelectedDevice?.BluetoothAddress ?? 0:X12}, tool={SelectedTool}, trigger={TriggerMode}", "OnboardingViewModel");
            ResetTranscriptionVerificationState(clearText: true);
            ConfirmExternalTranscription = false;
        }
        UpdateStepMetadata();
    }

    [RelayCommand]
    public void ApplyPreset(string toolName)
    {
        if (Enum.TryParse<TargetInputTool>(toolName, out var tool))
        {
            var definition = VoiceInputToolCatalog.Get(tool);
            SelectedTool = tool;
            ShortcutText = definition.DefaultShortcut;
            SyncShortcutOptionFromText(ShortcutText);
            TriggerMode = definition.DefaultTriggerMode;
            ValidationError = string.Empty;
        }
    }

    [RelayCommand]
    public void FixIncompatibleTriggerMode()
    {
        TriggerMode = VoiceInputToolCatalog.Get(SelectedTool).DefaultTriggerMode;
        ValidationError = string.Empty;
    }

    public bool ValidateToolConfig()
    {
        if (IsTriggerModeIncompatible)
        {
            ValidationError = TriggerModeConflictMessage;
            return false;
        }
        if (UsbKeyboardDriver?.NeedsElevation == true)
        {
            ValidationError = AppLocalization.Get("Onboarding_Err_UsbNeedAdmin");
            return false;
        }
        if (UsbKeyboardDriver is { IsReady: false } keyboard)
        {
            ValidationError = keyboard.StatusMessage;
            return false;
        }
        if (!NativeInputSender.TryParseShortcut(ShortcutText, out _, out _))
        {
            ValidationError = AppLocalization.Get("Onboarding_Err_InvalidShortcut");
            return false;
        }
        ValidationError = string.Empty;
        return true;
    }

    public bool CanProceedToNextStep => CurrentWizardStep switch
    {
        WizardStep.DriverCheck =>
            IsVbCableReady &&
            UsbKeyboardDriver is not { IsReady: false },
        WizardStep.DeviceConnect => IsDeviceConnected,
        WizardStep.ButtonTest => HasButtonTested,
        WizardStep.AudioTest => HasAudioTested,
        WizardStep.ImeConfig =>
            !IsTriggerModeIncompatible &&
            UsbKeyboardDriver?.NeedsElevation != true &&
            UsbKeyboardDriver is not { IsReady: false } &&
            NativeInputSender.TryParseShortcut(ShortcutText, out _, out _),
        WizardStep.TranscriptionVerify =>
            string.IsNullOrEmpty(_lastShortcutDispatchError) &&
            _hasVoiceTranscriptionSessionOccurred &&
            _verificationSessionHadShortcut &&
            _verificationSessionHadAudio &&
            ((CanConfirmExternalTranscription && ConfirmExternalTranscription) ||
             (!string.IsNullOrWhiteSpace(TranscriptionTestText) && _hasTranscriptionTextChangedThisRound)) &&
            IsTranscriptionVerified,
        WizardStep.Complete => true,
        _ => true
    };

    public string NextButtonText => AppLocalization.Get(CurrentStep == TotalSteps ? "Common_Done" : "Common_Next");
    public bool CanGoPrevious => CurrentStep > 1;

    internal void StopScanIfNeeded()
    {
        if (!IsScanning) return;
        _bt.StopScanning();
        IsScanning = false;
    }

    [RelayCommand]
    public void NextStep()
    {
        ValidationError = string.Empty;
        if (CurrentWizardStep == WizardStep.DeviceConnect && IsScanning)
        {
            _bt.StopScanning();
            IsScanning = false;
        }

        // Validation gates for each step
        switch (CurrentWizardStep)
        {
            case WizardStep.DriverCheck:
                if (!IsVbCableReady)
                {
                    RefreshDriverStatus();
                }
                if (DriverStatus != DriverReadinessStatus.Ready)
                {
                    ValidationError = AppLocalization.Get(DriverStatus == DriverReadinessStatus.Disabled
                        ? "Onboarding_Err_DriverDisabled"
                        : "Onboarding_Err_DriverNotReady");
                    return;
                }
                if (CableOutputStatus != CableOutputReadiness.Active)
                {
                    ValidationError = DriverCheckVbCableDescription;
                    return;
                }
                if (UsbKeyboardDriver is { IsReady: false } keyboard)
                {
                    ValidationError = keyboard.StatusMessage;
                    return;
                }
                break;

            case WizardStep.DeviceConnect:
                IsDeviceConnected = IsSelectedDeviceReady();
                if (!IsDeviceConnected)
                {
                    ValidationError = AppLocalization.Get("Onboarding_Err_DeviceNotConnected");
                    AppLogger.Warn(
                        $"DeviceConnect blocked: IsDeviceConnected={IsDeviceConnected}, ManagerReady={_bt.IsReady}, State={_connectionStatusState}, name='{SelectedDevice?.Name ?? "none"}', addr=0x{SelectedDevice?.BluetoothAddress ?? 0:X12}",
                        "OnboardingViewModel");
                    return;
                }
                break;

            case WizardStep.ButtonTest:
                if (!HasButtonTested)
                {
                    ValidationError = AppLocalization.Get("Onboarding_Err_ButtonNotTested");
                    return;
                }
                break;

            case WizardStep.AudioTest:
                if (!HasAudioTested)
                {
                    ValidationError = AppLocalization.Get("Onboarding_Err_AudioNotTested");
                    return;
                }
                break;

            case WizardStep.ImeConfig:
                if (!ValidateToolConfig()) return;
                break;

            case WizardStep.TranscriptionVerify:
                AppLogger.Info($"Transcription verification submitted: shortcutError={_lastShortcutDispatchError != null}, sessionEnded={_hasVoiceTranscriptionSessionOccurred}, hasText={_hasTranscriptionTextChangedThisRound}, confirmed={IsTranscriptionVerified}", "OnboardingViewModel");
                if (!string.IsNullOrEmpty(_lastShortcutDispatchError))
                {
                    ValidationError = _lastShortcutDispatchError;
                    return;
                }
                if (!_hasVoiceTranscriptionSessionOccurred)
                {
                    ValidationError = AppLocalization.Get("Onboarding_Err_NoVoiceSession");
                    return;
                }
                bool external = CanConfirmExternalTranscription && ConfirmExternalTranscription;
                if (!_verificationSessionHadShortcut || !_verificationSessionHadAudio)
                {
                    ValidationError = AppLocalization.Get("Onboarding_Err_IncompleteVoiceTest");
                    return;
                }
                if (!external && (string.IsNullOrWhiteSpace(TranscriptionTestText) || !_hasTranscriptionTextChangedThisRound))
                {
                    ValidationError = AppLocalization.Get("Onboarding_Err_EmptyTranscription") +
                        (CableOutputStatus == CableOutputReadiness.Active
                            ? AppLocalization.Get("Onboarding_Err_EmptyTranscriptionHint")
                            : DriverStatusMessage);
                    return;
                }
                if (!IsTranscriptionVerified)
                {
                    ValidationError = AppLocalization.Get("Onboarding_Err_NotVerified");
                    return;
                }
                break;
        }

        AdvanceStep();
    }

    private bool CanSkipOrdinaryButtonTest() =>
        CurrentWizardStep == WizardStep.ButtonTest && IsDeviceConnected && !HasButtonTested;

    [RelayCommand(CanExecute = nameof(CanSkipOrdinaryButtonTest))]
    private void SkipOrdinaryButtonTest()
    {
        if (!CanSkipOrdinaryButtonTest()) return;
        AppLogger.Info("Ordinary button verification skipped by user", "OnboardingViewModel");
        ValidationError = string.Empty;
        AdvanceStep();
    }

    private void AdvanceStep()
    {
        if (CurrentStep < TotalSteps)
        {
            AppLogger.Info($"Wizard progressing from Step {CurrentStep} to {CurrentStep + 1} ({CurrentWizardStep})", "OnboardingViewModel");
            CurrentStep++;
            UpdateStepMetadata();
        }
        else
        {
            Complete();
        }
    }

    [RelayCommand]
    public void SkipSetup()
    {
        if (!CanSkipSetup) return;
        if (CurrentWizardStep is WizardStep.AudioTest or WizardStep.TranscriptionVerify)
            _ = _bt.StopVoiceSessionAsync();
        if (!_config.TrySaveOnboarding(null, null, completed: false, out _))
        {
            ValidationError = AppLocalization.Get("Onboarding_Err_SaveFailed");
            return;
        }
        AppLogger.Info($"First-time setup skipped at {CurrentWizardStep}", "OnboardingViewModel");
        RequestClose?.Invoke();
    }

    [RelayCommand]
    public void OpenVoiceVerificationHelp() => AppLinks.OpenExternalUrl(AppLinks.InputMethodsFaqUrl);

    [RelayCommand]
    public void PreviousStep()
    {
        ValidationError = string.Empty;
        if (CurrentStep > 1)
        {
            CurrentStep--;
            UpdateStepMetadata();
        }
    }

    [RelayCommand]
    public void Complete()
    {
        if (Mode == WizardMode.Full)
        {
            if (DriverStatus != DriverReadinessStatus.Ready)
            {
                RefreshDriverStatus();
            }
            if (DriverStatus != DriverReadinessStatus.Ready)
            {
                ValidationError = AppLocalization.Get("Onboarding_Err_DriverIncomplete");
                return;
            }
            IsDeviceConnected = IsSelectedDeviceReady();
            if (!IsDeviceConnected)
            {
                ValidationError = AppLocalization.Get("Onboarding_Err_DeviceRequiredFull");
                return;
            }
        }
        else if (Mode == WizardMode.DeviceOnly)
        {
            IsDeviceConnected = IsSelectedDeviceReady();
            if (!IsDeviceConnected)
            {
                ValidationError = AppLocalization.Get("Onboarding_Err_DeviceRequiredAdd");
                return;
            }
        }
        InputToolConfig? tool = null;
        if (HasCompletionVoiceMode)
        {
            if (!ValidateToolConfig()) return;
            tool = new InputToolConfig
            {
                Tool = SelectedTool,
                TriggerMode = TriggerMode,
                Shortcut = ShortcutText
            };
        }

        if (SelectedDevice != null)
        {
            if (string.IsNullOrEmpty(SelectedDevice.HidDevicePath) && SelectedDevice.BluetoothAddress != 0)
            {
                var info = HidDeviceReader.FindBestDevice(SelectedDevice.BluetoothAddress);
                if (info != null)
                {
                    SelectedDevice.HidDevicePath = info.Path;
                    SelectedDevice.HidUsagePage = info.UsagePage;
                    SelectedDevice.HidUsage = info.Usage;
                    SelectedDevice.HidReportLength = info.InputReportByteLength;
                    SelectedDevice.HidCaptureStatus = AppLocalization.Get("Devices_HidStatus_Ready");
                }
            }
        }

        if (!_config.TrySaveOnboarding(
                tool,
                SelectedDevice,
                Mode == WizardMode.Full ? true : null,
                out var savedDevice,
                customNameOverride: SelectedDevice != null ? _pendingSelectedDeviceAlias : null,
                voiceModeIndex: TargetVoiceModeIndex,
                voiceModeName: HasCompletionVoiceMode ? _pendingVoiceModeName : null,
                activateSavedVoiceMode: Mode == WizardMode.Full))
        {
            ValidationError = AppLocalization.Get("Onboarding_Err_SaveFailed");
            return;
        }
        SelectedDevice = savedDevice;
        IsCompleted = true;
        AppLogger.Info($"Wizard completed (Mode={Mode}) and configuration saved", "OnboardingViewModel");
        RequestClose?.Invoke();
    }

    private void UpdateStepMetadata()
    {
        string? stepNameKey = CurrentWizardStep switch
        {
            WizardStep.DriverCheck => "Onboarding_StepName_DriverCheck",
            WizardStep.DeviceConnect => "Onboarding_StepName_DeviceConnect",
            WizardStep.ButtonTest => "Onboarding_StepName_ButtonTest",
            WizardStep.AudioTest => "Onboarding_StepName_AudioTest",
            WizardStep.ImeConfig => "Onboarding_StepName_ImeConfig",
            WizardStep.TranscriptionVerify => "Onboarding_StepName_TranscriptionVerify",
            WizardStep.Complete => Mode switch
            {
                WizardMode.DeviceOnly => "Onboarding_StepName_Complete_Dev",
                WizardMode.Integration => "Onboarding_StepName_Complete_Int",
                _ => "Onboarding_StepName_Complete_Full"
            },
            _ => null
        };

        StepTitle = stepNameKey != null
            ? AppLocalization.Format("Onboarding_StepTitleFmt", CurrentStep, AppLocalization.Get(stepNameKey))
            : Mode switch
            {
                WizardMode.Integration => AppLocalization.Get("Onboarding_Step_Int_Default"),
                WizardMode.DeviceOnly => AppLocalization.Get("Onboarding_Step_Dev_Default"),
                _ => AppLocalization.Get("Onboarding_Step_Full_Default")
            };

        OnPropertyChanged(nameof(CurrentWizardStep));
        OnPropertyChanged(nameof(StepProgressText));
        OnPropertyChanged(nameof(ShowFooterLanguageSelector));
        OnPropertyChanged(nameof(ShowPreviousButton));
        RebuildStepItems();
        OnPropertyChanged(nameof(CompleteSummaryTitle));
        OnPropertyChanged(nameof(CompleteSummaryDescription));
        OnPropertyChanged(nameof(NextButtonText));
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanProceedToNextStep));
    }
}
