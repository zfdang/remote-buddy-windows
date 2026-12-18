// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Integrations;
using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.App.ViewModels;

public enum AppIntegrationNoticeTone
{
    Info,
    Success,
    Warning
}

public partial class CustomAppIntegrationItemViewModel : ObservableObject
{
    private readonly Action<CustomAppIntegrationItemViewModel, bool> _onEnabledToggled;
    private bool _suppressCallback;

    public CustomApplicationIntegration Model { get; }

    public string Id => Model.Id;
    public string DisplayName => Model.DisplayName;
    public string ProcessName => Model.ProcessName;

    public bool HasTarget => Model.HasTarget;

    private bool _isEnabled;
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (SetProperty(ref _isEnabled, value))
            {
                Model.IsEnabled = value;
                if (!_suppressCallback)
                {
                    _onEnabledToggled(this, value);
                }
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RecordButtonText))]
    [NotifyPropertyChangedFor(nameof(CanTestFocus))]
    private bool _isRecording;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTestFocus))]
    private bool _isTesting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestStatus))]
    private string _testStatusText = string.Empty;

    [ObservableProperty]
    private string _testStatusColor = "#44FF88";

    public bool HasTestStatus => !string.IsNullOrEmpty(TestStatusText);

    public bool CanTestFocus => HasTarget && !IsRecording && !IsTesting;

    public string RecordButtonText => IsRecording
        ? AppLocalization.Get("AppInt_Custom_RecordingBtn")
        : AppLocalization.Get(HasTarget ? "AppInt_Custom_RerecordBtn" : "AppInt_Custom_RecordBtn");

    public string TargetTypeBadgeText => !HasTarget
        ? AppLocalization.Get("AppInt_Custom_Badge_Unrecorded")
        : Model.Target!.Kind == CustomIntegrationTargetKind.UiAutomation
            ? AppLocalization.Get("AppInt_Custom_Badge_Uia")
            : AppLocalization.Get("AppInt_Custom_Badge_Coord");

    public string TargetTypeBadgeForeground => !HasTarget
        ? "#FFB347"
        : Model.Target!.Kind == CustomIntegrationTargetKind.UiAutomation
            ? "#44FF88"
            : "#82C4FF";

    public string TargetTypeBadgeBackground => !HasTarget
        ? "#3D2E18"
        : Model.Target!.Kind == CustomIntegrationTargetKind.UiAutomation
            ? "#1C3827"
            : "#1B3C5E";

    public string TargetTypeBadgeBorder => !HasTarget
        ? "#8A5A1A"
        : Model.Target!.Kind == CustomIntegrationTargetKind.UiAutomation
            ? "#2D6A42"
            : "#2F5987";

    private string TargetIdentifier =>
        !string.IsNullOrWhiteSpace(ProcessName)
            ? ProcessName
            : Model.PackageFamilyName ?? DisplayName;

    public string TargetDescription
    {
        get
        {
            if (!HasTarget)
                return AppLocalization.Format("AppInt_Custom_Desc_Unrecorded", TargetIdentifier);

            if (Model.Target!.Kind == CustomIntegrationTargetKind.UiAutomation &&
                Model.Target.UiAutomation is { } uia)
            {
                return AppLocalization.Format("AppInt_Custom_Desc_Uia", uia.SummaryLabel, TargetIdentifier);
            }

            if (Model.Target.Coordinate is { } coord)
            {
                int xPct = (int)Math.Round(coord.HorizontalRatio * 100);
                int yPct = (int)Math.Round(coord.VerticalRatio * 100);
                return AppLocalization.Format("AppInt_Custom_Desc_Coord", xPct, yPct, TargetIdentifier);
            }

            return TargetIdentifier;
        }
    }

    public CustomAppIntegrationItemViewModel(
        CustomApplicationIntegration model,
        Action<CustomAppIntegrationItemViewModel, bool> onEnabledToggled)
    {
        Model = model;
        _onEnabledToggled = onEnabledToggled;
        _isEnabled = model.IsEnabled && model.HasTarget;
    }

    internal void SetEnabledWithoutCallback(bool value)
    {
        _suppressCallback = true;
        try
        {
            IsEnabled = value;
        }
        finally
        {
            _suppressCallback = false;
        }
    }

    internal void RefreshDisplay()
    {
        OnPropertyChanged(nameof(HasTarget));
        OnPropertyChanged(nameof(CanTestFocus));
        OnPropertyChanged(nameof(RecordButtonText));
        OnPropertyChanged(nameof(TargetTypeBadgeText));
        OnPropertyChanged(nameof(TargetTypeBadgeForeground));
        OnPropertyChanged(nameof(TargetTypeBadgeBackground));
        OnPropertyChanged(nameof(TargetTypeBadgeBorder));
        OnPropertyChanged(nameof(TargetDescription));
    }

    public override string ToString() => DisplayName;
}

public partial class AppIntegrationViewModel
{
    private CancellationTokenSource? _activeOperationCts;

    public ObservableCollection<CustomAppIntegrationItemViewModel> CustomApplications { get; } = new();

    public bool HasCustomApplications => CustomApplications.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string _noticeMessage = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoticeBackground))]
    [NotifyPropertyChangedFor(nameof(NoticeBorder))]
    [NotifyPropertyChangedFor(nameof(NoticeForeground))]
    private AppIntegrationNoticeTone _noticeTone = AppIntegrationNoticeTone.Info;

    [ObservableProperty]
    private bool _isRecordingAny;

    public bool HasNotice => !string.IsNullOrEmpty(NoticeMessage);

    public string NoticeBackground => NoticeTone switch
    {
        AppIntegrationNoticeTone.Success => "#1C3827",
        AppIntegrationNoticeTone.Warning => "#3D2E18",
        _ => "#1E2836"
    };

    public string NoticeBorder => NoticeTone switch
    {
        AppIntegrationNoticeTone.Success => "#2D6A42",
        AppIntegrationNoticeTone.Warning => "#8A5A1A",
        _ => "#385373"
    };

    public string NoticeForeground => NoticeTone switch
    {
        AppIntegrationNoticeTone.Success => "#44FF88",
        AppIntegrationNoticeTone.Warning => "#FFB347",
        _ => "#88CCFF"
    };

    internal void LoadCustomIntegrations()
    {
        CancelActiveCustomOperations();
        CustomApplications.Clear();
        var items = CustomApplicationIntegrationPolicy.Sanitize(
            _config.Current.CustomAppIntegrations,
            _config.Current.AppIntegrations);
        foreach (var model in items)
        {
            CustomApplications.Add(new CustomAppIntegrationItemViewModel(model, OnCustomItemEnabledToggled));
        }
        OnPropertyChanged(nameof(HasCustomApplications));
    }

    internal void RefreshCustomLocalization()
    {
        foreach (var item in CustomApplications)
        {
            item.RefreshDisplay();
        }
    }

    public bool AddCustomApp(
        string displayName,
        string? processName,
        string? executablePath,
        string? packageFamilyName = null,
        string? applicationUserModelId = null)
    {
        string? exePath = string.IsNullOrWhiteSpace(executablePath) ? null : executablePath.Trim();
        string resolvedProcess = CustomApplicationIntegrationPolicy.NormalizeProcessName(processName);
        if (string.IsNullOrEmpty(resolvedProcess) && !string.IsNullOrEmpty(exePath))
            resolvedProcess = CustomApplicationIntegrationPolicy.NormalizeProcessName(Path.GetFileNameWithoutExtension(exePath));

        string? resolvedPfn = string.IsNullOrWhiteSpace(packageFamilyName) ? null : packageFamilyName.Trim();
        if (!string.IsNullOrEmpty(exePath))
        {
            string? derivedPfn = RemoteBuddy.Core.Models.ApplicationButtonProfile.GetPackageFamilyNameFromPath(exePath);
            if (string.IsNullOrEmpty(resolvedPfn) && derivedPfn != null)
            {
                resolvedPfn = derivedPfn;
            }
            else if (resolvedPfn != null && resolvedPfn.Contains("__", StringComparison.Ordinal) && derivedPfn != null)
            {
                resolvedPfn = derivedPfn;
            }
        }

        if (string.IsNullOrEmpty(resolvedProcess) && string.IsNullOrEmpty(resolvedPfn))
        {
            SetNotice(AppLocalization.Get("AppInt_Notice_InvalidApp"), AppIntegrationNoticeTone.Warning);
            return false;
        }

        if (CustomApplicationIntegrationPolicy.IsRemoteBuddyProcess(resolvedProcess, exePath))
        {
            SetNotice(AppLocalization.Get("AppInt_Notice_CannotAddSelf"), AppIntegrationNoticeTone.Warning);
            return false;
        }

        if (CustomApplicationIntegrationPolicy.IsBlockedByEnabledBuiltIn(
                resolvedProcess,
                exePath,
                _config.Current.AppIntegrations,
                out var blockingBuiltIn) &&
            blockingBuiltIn != null)
        {
            SetNotice(
                AppLocalization.Format("AppInt_Notice_BuiltInEnabled", blockingBuiltIn.GetDisplayName()),
                AppIntegrationNoticeTone.Warning);
            return false;
        }

        string resolvedName = string.IsNullOrWhiteSpace(displayName)
            ? (!string.IsNullOrEmpty(resolvedProcess) ? resolvedProcess : resolvedPfn!)
            : displayName.Trim();

        if (CustomApplications.Any(existing =>
                existing.Model.MatchesApplication(resolvedProcess, exePath, resolvedPfn)))
        {
            SetNotice(
                AppLocalization.Format("AppInt_Notice_AlreadyAdded", resolvedName),
                AppIntegrationNoticeTone.Info);
            return false;
        }

        var created = new CustomApplicationIntegration
        {
            Id = Guid.NewGuid().ToString("N"),
            DisplayName = resolvedName,
            ProcessName = resolvedProcess,
            ExecutablePath = exePath,
            PackageFamilyName = resolvedPfn,
            ApplicationUserModelId = string.IsNullOrWhiteSpace(applicationUserModelId) ? null : applicationUserModelId.Trim(),
            IsEnabled = false,
            Target = null
        };

        var vm = new CustomAppIntegrationItemViewModel(created, OnCustomItemEnabledToggled);
        CustomApplications.Add(vm);
        SaveCustomIntegrations();
        OnPropertyChanged(nameof(HasCustomApplications));

        AppLogger.Info(
            $"Added custom application integration: app={created.DisplayName}, proc={created.ProcessName}",
            "AppIntegrationViewModel");
        SetNotice(
            AppLocalization.Format("AppInt_Notice_AddedPromptRecord", created.DisplayName),
            AppIntegrationNoticeTone.Info);
        return true;
    }

    private void OnCustomItemEnabledToggled(CustomAppIntegrationItemViewModel item, bool enabled)
    {
        if (enabled)
        {
            if (!item.HasTarget)
            {
                item.SetEnabledWithoutCallback(false);
                SetNotice(
                    AppLocalization.Format("AppInt_Notice_RecordBeforeEnable", item.DisplayName),
                    AppIntegrationNoticeTone.Warning);
                return;
            }

            if (CustomApplicationIntegrationPolicy.IsBlockedByEnabledBuiltIn(
                    item.Model,
                    _config.Current.AppIntegrations,
                    out var blockingBuiltIn) &&
                blockingBuiltIn != null)
            {
                item.SetEnabledWithoutCallback(false);
                SetNotice(
                    AppLocalization.Format("AppInt_Notice_BuiltInEnabled", blockingBuiltIn.GetDisplayName()),
                    AppIntegrationNoticeTone.Warning);
                return;
            }
        }

        SaveCustomIntegrations();
    }

    private void DisableConflictingCustomIntegrationsForBuiltIn(string builtInId)
    {
        if (!AppIntegrationCatalog.TryGetById(builtInId, out var builtIn))
            return;

        bool changed = false;
        CustomAppIntegrationItemViewModel? disabledItem = null;
        foreach (var custom in CustomApplications)
        {
            if (custom.IsEnabled &&
                string.Equals(
                    CustomApplicationIntegrationPolicy.FindMatchingBuiltIn(custom.Model)?.Id,
                    builtIn.Id,
                    StringComparison.OrdinalIgnoreCase))
            {
                custom.SetEnabledWithoutCallback(false);
                disabledItem = custom;
                changed = true;
            }
        }

        if (changed)
        {
            SaveCustomIntegrations();
            if (disabledItem != null)
            {
                SetNotice(
                    AppLocalization.Format("AppInt_Notice_CustomDisabledByBuiltIn", builtIn.GetDisplayName(), disabledItem.DisplayName),
                    AppIntegrationNoticeTone.Info);
            }
        }
    }

    [RelayCommand]
    public async Task RecordCustomIntegrationAsync(CustomAppIntegrationItemViewModel? item)
    {
        if (item == null) return;

        if (item.IsRecording)
        {
            CancelActiveCustomOperations();
            return;
        }

        if (CustomApplicationIntegrationPolicy.IsBlockedByEnabledBuiltIn(
                item.Model,
                _config.Current.AppIntegrations,
                out var blockingBuiltIn) &&
            blockingBuiltIn != null)
        {
            SetNotice(
                AppLocalization.Format("AppInt_Notice_BuiltInEnabled", blockingBuiltIn.GetDisplayName()),
                AppIntegrationNoticeTone.Warning);
            return;
        }

        CancelActiveCustomOperations();
        var cts = new CancellationTokenSource();
        _activeOperationCts = cts;
        IsRecordingAny = true;
        item.IsRecording = true;
        item.TestStatusText = string.Empty;

        try
        {
            var result = await _captureService.CaptureAsync(item.Model.Clone(), cts.Token);
            if (!CustomApplications.Contains(item))
                return;

            switch (result.Status)
            {
                case CustomIntegrationCaptureStatus.SuccessUiAutomation when result.Target != null:
                case CustomIntegrationCaptureStatus.SuccessWindowCoordinate when result.Target != null:
                    item.Model.Target = result.Target.Clone();
                    if (CustomApplicationIntegrationPolicy.IsBlockedByEnabledBuiltIn(
                            item.Model,
                            _config.Current.AppIntegrations,
                            out var nowBlocking) &&
                        nowBlocking != null)
                    {
                        item.SetEnabledWithoutCallback(false);
                        item.RefreshDisplay();
                        SaveCustomIntegrations();
                        SetNotice(
                            AppLocalization.Format("AppInt_Notice_BuiltInEnabled", nowBlocking.GetDisplayName()),
                            AppIntegrationNoticeTone.Warning);
                    }
                    else
                    {
                        item.SetEnabledWithoutCallback(true);
                        item.RefreshDisplay();
                        SaveCustomIntegrations();
                        string successKey = result.Status == CustomIntegrationCaptureStatus.SuccessUiAutomation
                            ? "AppInt_Notice_RecordSuccessUia"
                            : "AppInt_Notice_RecordSuccessCoord";
                        SetNotice(
                            AppLocalization.Format(successKey, item.DisplayName),
                            AppIntegrationNoticeTone.Success);
                    }
                    break;

                case CustomIntegrationCaptureStatus.SensitiveFieldBlocked:
                    SetNotice(AppLocalization.Get("AppInt_Notice_SensitiveBlocked"), AppIntegrationNoticeTone.Warning);
                    break;

                case CustomIntegrationCaptureStatus.LaunchFailed:
                    SetNotice(
                        AppLocalization.Format("AppInt_Notice_LaunchFailed", item.DisplayName),
                        AppIntegrationNoticeTone.Warning);
                    break;

                case CustomIntegrationCaptureStatus.TimedOut:
                    SetNotice(AppLocalization.Get("AppInt_Notice_RecordTimeout"), AppIntegrationNoticeTone.Warning);
                    break;

                case CustomIntegrationCaptureStatus.Cancelled:
                    SetNotice(AppLocalization.Get("AppInt_Notice_RecordCancelled"), AppIntegrationNoticeTone.Info);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            if (CustomApplications.Contains(item))
            {
                SetNotice(AppLocalization.Get("AppInt_Notice_RecordCancelled"), AppIntegrationNoticeTone.Info);
            }
        }
        finally
        {
            item.IsRecording = false;
            IsRecordingAny = CustomApplications.Any(app => app.IsRecording);
            if (ReferenceEquals(_activeOperationCts, cts))
            {
                _activeOperationCts = null;
            }
            cts.Dispose();
        }
    }

    [RelayCommand]
    public async Task TestCustomIntegrationAsync(CustomAppIntegrationItemViewModel? item)
    {
        if (item == null || !item.HasTarget || item.IsTesting || item.IsRecording)
            return;

        if (CustomApplicationIntegrationPolicy.IsBlockedByEnabledBuiltIn(
                item.Model,
                _config.Current.AppIntegrations,
                out var blockingBuiltIn) &&
            blockingBuiltIn != null)
        {
            SetNotice(
                AppLocalization.Format("AppInt_Notice_BuiltInEnabled", blockingBuiltIn.GetDisplayName()),
                AppIntegrationNoticeTone.Warning);
            return;
        }

        CancelActiveCustomOperations();
        var cts = new CancellationTokenSource();
        _activeOperationCts = cts;
        item.IsTesting = true;
        item.TestStatusColor = "#88CCFF";
        item.TestStatusText = AppLocalization.Get("AppInt_Custom_Testing");

        try
        {
            var result = await _testFocusHandler(item.Model.Clone(), cts.Token);
            switch (result)
            {
                case AppFocusResult.ComposerFocused:
                case AppFocusResult.ExistingInput:
                    item.TestStatusColor = "#44FF88";
                    item.TestStatusText = AppLocalization.Get("AppInt_Test_Success");
                    break;

                case AppFocusResult.ForegroundChanged:
                    item.TestStatusColor = "#FFB347";
                    item.TestStatusText = AppLocalization.Get("AppInt_Test_WindowNotActive");
                    break;

                case AppFocusResult.TimedOut:
                    item.TestStatusColor = "#FFB347";
                    item.TestStatusText = AppLocalization.Get("AppInt_Test_TimedOut");
                    break;

                default:
                    item.TestStatusColor = "#FF6666";
                    item.TestStatusText = AppLocalization.Get("AppInt_Test_Failed");
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            item.TestStatusText = string.Empty;
        }
        finally
        {
            item.IsTesting = false;
            if (ReferenceEquals(_activeOperationCts, cts))
            {
                _activeOperationCts = null;
            }
            cts.Dispose();
        }
    }

    [RelayCommand]
    public void RemoveCustomIntegration(CustomAppIntegrationItemViewModel? item)
    {
        if (item == null) return;

        if (item.IsRecording || item.IsTesting)
        {
            CancelActiveCustomOperations();
        }

        if (CustomApplications.Remove(item))
        {
            SaveCustomIntegrations();
            OnPropertyChanged(nameof(HasCustomApplications));
            AppLogger.Info(
                $"Removed custom application integration: app={item.DisplayName}, proc={item.ProcessName}",
                "AppIntegrationViewModel");
        }
    }

    [RelayCommand]
    public void DismissNotice()
    {
        NoticeMessage = string.Empty;
    }

    private void SetNotice(string message, AppIntegrationNoticeTone tone)
    {
        NoticeTone = tone;
        NoticeMessage = message;
    }

    private void SaveCustomIntegrations()
    {
        var snapshot = CustomApplications.Select(item => item.Model.Clone()).ToList();
        _config.Update(cfg =>
        {
            cfg.CustomAppIntegrations = CustomApplicationIntegrationPolicy.Sanitize(snapshot, cfg.AppIntegrations);
        });
        SettingsChanged?.Invoke();
    }

    private void CancelActiveCustomOperations()
    {
        var cts = _activeOperationCts;
        _activeOperationCts = null;
        if (cts != null)
        {
            try { cts.Cancel(); } catch { }
        }
    }
}
