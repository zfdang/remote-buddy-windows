// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Integrations;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.ViewModels;

public enum AppIntegrationNoticeTone
{
    Info,
    Success,
    Warning
}

public partial class AppIntegrationEntryViewModel : ObservableObject
{
    private readonly Action<AppIntegrationEntryViewModel, AppFocusMode> _onFocusModeSelected;
    private readonly Action<AppIntegrationEntryViewModel, bool> _onNativeVoiceEnabledToggled;
    private readonly Action<AppIntegrationEntryViewModel, AppNativeVoiceGestureMode> _onNativeVoiceGestureSelected;

    private readonly Action<AppIntegrationEntryViewModel> _onExpanded;
    private bool _isExpanded;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value) && value)
                _onExpanded(this);
        }
    }

    public AppIntegrationEntry Entry { get; private set; }

    public string Id => Entry.Id;
    public string DisplayName => Entry.DisplayName;
    public bool HasBuiltInFocus => Entry.HasBuiltInFocus;
    public bool IsRemovable => Entry.IsRemovable;

    public string FocusModeGroupName => $"FocusMode_{Id}";
    public string GestureModeGroupName => $"GestureMode_{Id}";

    public AppFocusMode FocusMode => Entry.FocusMode;

    public bool IsFocusOff
    {
        get => Entry.FocusMode == AppFocusMode.Off;
        set
        {
            if (value && Entry.FocusMode != AppFocusMode.Off)
                _onFocusModeSelected(this, AppFocusMode.Off);
        }
    }

    public bool IsFocusBuiltIn
    {
        get => Entry.FocusMode == AppFocusMode.BuiltIn;
        set
        {
            if (value && HasBuiltInFocus && Entry.FocusMode != AppFocusMode.BuiltIn)
                _onFocusModeSelected(this, AppFocusMode.BuiltIn);
        }
    }

    public bool IsFocusCustom
    {
        get => Entry.FocusMode == AppFocusMode.Custom;
        set
        {
            if (value && Entry.FocusMode != AppFocusMode.Custom)
                _onFocusModeSelected(this, AppFocusMode.Custom);
        }
    }

    public bool HasCustomFocusTarget => Entry.CustomFocusTarget?.IsValid == true;
    public bool IsFocusActive => Entry.IsFocusActive;
    public bool ShowCustomFocusWarning => Entry.FocusMode == AppFocusMode.Custom && !HasCustomFocusTarget;

    public string FocusSummary => AppLocalization.Get(Entry.FocusMode switch
    {
        AppFocusMode.BuiltIn => "AppInt_Focus_Mode_BuiltIn",
        AppFocusMode.Custom when !HasCustomFocusTarget => "AppInt_Custom_Badge_Unrecorded",
        AppFocusMode.Custom => "AppInt_Focus_Mode_Custom",
        _ => "AppInt_Focus_Mode_Off"
    });

    private string TargetIdentifier
    {
        get
        {
            if (Entry.UserIntegration is { } user)
            {
                return !string.IsNullOrWhiteSpace(user.ProcessName)
                    ? user.ProcessName
                    : user.PackageFamilyName ?? DisplayName;
            }
            if (Entry.CatalogDefinition is { } def && def.Launch.ProcessNames.Count > 0)
            {
                if (!string.IsNullOrWhiteSpace(Entry.CustomFocusTarget?.TargetProcessName))
                    return Entry.CustomFocusTarget.TargetProcessName;

                return string.Join(" / ", def.Launch.ProcessNames);
            }
            return DisplayName;
        }
    }

    public string FocusDescription
    {
        get
        {
            switch (Entry.FocusMode)
            {
                case AppFocusMode.Off:
                    return AppLocalization.Get("AppInt_Focus_Detail_Off");

                case AppFocusMode.BuiltIn:
                    return Entry.BuiltInFocusDetailKey != null
                        ? AppLocalization.Get(Entry.BuiltInFocusDetailKey)
                        : string.Empty;

                case AppFocusMode.Custom:
                    if (!HasCustomFocusTarget)
                        return AppLocalization.Format("AppInt_Custom_Desc_Unrecorded", TargetIdentifier);

                    if (Entry.CustomFocusTarget!.Kind == CustomIntegrationTargetKind.UiAutomation &&
                        Entry.CustomFocusTarget.UiAutomation is { } uia)
                    {
                        return AppLocalization.Format("AppInt_Custom_Desc_Uia", uia.SummaryLabel, TargetIdentifier);
                    }

                    if (Entry.CustomFocusTarget.Coordinate is { } coord)
                    {
                        int xPct = (int)Math.Round(coord.HorizontalRatio * 100);
                        int yPct = (int)Math.Round(coord.VerticalRatio * 100);
                        return AppLocalization.Format("AppInt_Custom_Desc_Coord", xPct, yPct, TargetIdentifier);
                    }

                    return TargetIdentifier;

                default:
                    return string.Empty;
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
    public bool CanTestFocus => HasCustomFocusTarget && !IsRecording && !IsTesting;

    public string RecordButtonText => IsRecording
        ? AppLocalization.Get("AppInt_Custom_RecordingBtn")
        : AppLocalization.Get(HasCustomFocusTarget ? "AppInt_Custom_RerecordBtn" : "AppInt_Custom_RecordBtn");

    public string TargetTypeBadgeText => !HasCustomFocusTarget
        ? AppLocalization.Get("AppInt_Custom_Badge_Unrecorded")
        : Entry.CustomFocusTarget!.Kind == CustomIntegrationTargetKind.UiAutomation
            ? AppLocalization.Get("AppInt_Custom_Badge_Uia")
            : AppLocalization.Get("AppInt_Custom_Badge_Coord");

    public string TargetTypeBadgeForeground => !HasCustomFocusTarget
        ? "#FFB347"
        : Entry.CustomFocusTarget!.Kind == CustomIntegrationTargetKind.UiAutomation
            ? "#44FF88"
            : "#82C4FF";

    public string TargetTypeBadgeBackground => !HasCustomFocusTarget
        ? "#3D2E18"
        : Entry.CustomFocusTarget!.Kind == CustomIntegrationTargetKind.UiAutomation
            ? "#1C3827"
            : "#1B3C5E";

    public string TargetTypeBadgeBorder => !HasCustomFocusTarget
        ? "#8A5A1A"
        : Entry.CustomFocusTarget!.Kind == CustomIntegrationTargetKind.UiAutomation
            ? "#2D6A42"
            : "#2F5987";

    // Native voice section
    public bool IsNativeVoiceActive => Entry.IsNativeVoiceActive;

    public bool IsNativeVoiceEnabled
    {
        get => Entry.IsNativeVoiceActive;
        set => _onNativeVoiceEnabledToggled(this, value);
    }

    public string? NativeVoiceShortcut => Entry.NativeVoice.Shortcut;
    public bool HasValidShortcut => Entry.NativeVoice.HasValidShortcut;

    public AppNativeVoiceGestureMode GestureMode => Entry.NativeVoice.GestureMode;

    public bool IsGestureToggle
    {
        get => Entry.NativeVoice.GestureMode == AppNativeVoiceGestureMode.Toggle;
        set
        {
            if (value && Entry.NativeVoice.GestureMode != AppNativeVoiceGestureMode.Toggle)
                _onNativeVoiceGestureSelected(this, AppNativeVoiceGestureMode.Toggle);
        }
    }

    public bool IsGestureHold
    {
        get => Entry.NativeVoice.GestureMode == AppNativeVoiceGestureMode.Hold;
        set
        {
            if (value && Entry.NativeVoice.GestureMode != AppNativeVoiceGestureMode.Hold)
                _onNativeVoiceGestureSelected(this, AppNativeVoiceGestureMode.Hold);
        }
    }

    public string NativeVoiceSummary => AppLocalization.Get(
        IsNativeVoiceActive ? "AppInt_VoiceMode_On" : "AppInt_VoiceMode_Off");
    public string MicHintText => AppLocalization.Get("AppInt_VoiceMode_MicHint");

    public string SummaryAccessibilityText =>
        $"{AppLocalization.Get("AppInt_Focus_SectionTitle")} {FocusSummary}, " +
        $"{AppLocalization.Get("AppInt_VoiceMode_SectionTitle")} {NativeVoiceSummary}";

    public string NativeVoiceToggleAccessibilityName =>
        $"{DisplayName} {AppLocalization.Get("AppInt_VoiceMode_ToggleLabel")}";

    public AppIntegrationEntryViewModel(
        AppIntegrationEntry entry,
        Action<AppIntegrationEntryViewModel, AppFocusMode> onFocusModeSelected,
        Action<AppIntegrationEntryViewModel, bool> onNativeVoiceEnabledToggled,
        Action<AppIntegrationEntryViewModel, AppNativeVoiceGestureMode> onNativeVoiceGestureSelected,
        Action<AppIntegrationEntryViewModel> onExpanded)
    {
        Entry = entry;
        _onExpanded = onExpanded;
        _onFocusModeSelected = onFocusModeSelected;
        _onNativeVoiceEnabledToggled = onNativeVoiceEnabledToggled;
        _onNativeVoiceGestureSelected = onNativeVoiceGestureSelected;
    }

    internal void UpdateEntry(AppIntegrationEntry entry)
    {
        Entry = entry;
        RefreshDisplay();
    }

    internal void NotifyNativeVoiceToggleState()
    {
        OnPropertyChanged(nameof(IsNativeVoiceActive));
        OnPropertyChanged(nameof(IsNativeVoiceEnabled));
    }

    internal void RefreshDisplay()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(FocusMode));
        OnPropertyChanged(nameof(IsFocusOff));
        OnPropertyChanged(nameof(IsFocusBuiltIn));
        OnPropertyChanged(nameof(IsFocusCustom));
        OnPropertyChanged(nameof(HasCustomFocusTarget));
        OnPropertyChanged(nameof(IsFocusActive));
        OnPropertyChanged(nameof(ShowCustomFocusWarning));
        OnPropertyChanged(nameof(FocusSummary));
        OnPropertyChanged(nameof(FocusDescription));
        OnPropertyChanged(nameof(CanTestFocus));
        OnPropertyChanged(nameof(RecordButtonText));
        OnPropertyChanged(nameof(TargetTypeBadgeText));
        OnPropertyChanged(nameof(TargetTypeBadgeForeground));
        OnPropertyChanged(nameof(TargetTypeBadgeBackground));
        OnPropertyChanged(nameof(TargetTypeBadgeBorder));
        OnPropertyChanged(nameof(IsNativeVoiceActive));
        OnPropertyChanged(nameof(IsNativeVoiceEnabled));
        OnPropertyChanged(nameof(NativeVoiceShortcut));
        OnPropertyChanged(nameof(HasValidShortcut));
        OnPropertyChanged(nameof(GestureMode));
        OnPropertyChanged(nameof(IsGestureToggle));
        OnPropertyChanged(nameof(IsGestureHold));
        OnPropertyChanged(nameof(NativeVoiceSummary));
        OnPropertyChanged(nameof(SummaryAccessibilityText));
        OnPropertyChanged(nameof(MicHintText));
        OnPropertyChanged(nameof(NativeVoiceToggleAccessibilityName));
    }

    public override string ToString() => DisplayName;
}

public partial class AppIntegrationViewModel
{
    private CancellationTokenSource? _activeOperationCts;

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

    private AppIntegrationEntryViewModel CreateEntryViewModel(AppIntegrationEntry entry) =>
        new(entry, OnFocusModeSelected, OnNativeVoiceEnabledToggled, OnNativeVoiceGestureSelected, OnEntryExpanded);

    private void OnEntryExpanded(AppIntegrationEntryViewModel current)
    {
        foreach (var item in Entries)
        {
            if (!ReferenceEquals(item, current))
                item.IsExpanded = false;
        }
    }

    private void SyncEntriesFromConfig()
    {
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

    private void SortEntriesInPlace()
    {
        var sorted = AppIntegrationEntry.Sort(Entries.Select(vm => vm.Entry));
        for (int targetIndex = 0; targetIndex < sorted.Count; targetIndex++)
        {
            int currentIndex = -1;
            for (int i = targetIndex; i < Entries.Count; i++)
            {
                if (string.Equals(Entries[i].Id, sorted[targetIndex].Id, StringComparison.Ordinal))
                {
                    currentIndex = i;
                    break;
                }
            }
            if (currentIndex >= 0 && currentIndex != targetIndex)
            {
                Entries.Move(currentIndex, targetIndex);
            }
        }
    }

    private void OnFocusModeSelected(AppIntegrationEntryViewModel item, AppFocusMode mode)
    {
        _config.Update(cfg => AppIntegrationPolicy.SetFocusMode(cfg, item.Id, mode));
        RefreshEntryFromConfig(item);
        SettingsChanged?.Invoke();
    }

    private void OnNativeVoiceEnabledToggled(AppIntegrationEntryViewModel item, bool enabled)
    {
        if (enabled && !item.HasValidShortcut)
        {
            string? initialShortcut = item.Entry.DefaultNativeVoicePreset?.Shortcut;
            string? picked = PickNativeVoiceShortcutHandler?.Invoke(item, initialShortcut);
            if (string.IsNullOrWhiteSpace(picked) || !ShortcutKeyParser.IsValid(picked))
            {
                item.NotifyNativeVoiceToggleState();
                return;
            }

            _config.Update(cfg =>
            {
                var updated = item.Entry.NativeVoice.Clone();
                updated.Shortcut = picked.Trim();
                updated.IsEnabled = true;
                AppIntegrationPolicy.SetNativeVoice(cfg, item.Id, updated);
            });
            RefreshEntryFromConfig(item);
            SettingsChanged?.Invoke();
            return;
        }

        _config.Update(cfg =>
        {
            var updated = item.Entry.NativeVoice.Clone();
            updated.IsEnabled = enabled;
            AppIntegrationPolicy.SetNativeVoice(cfg, item.Id, updated);
        });
        RefreshEntryFromConfig(item);
        SettingsChanged?.Invoke();
    }

    private void OnNativeVoiceGestureSelected(AppIntegrationEntryViewModel item, AppNativeVoiceGestureMode gestureMode)
    {
        _config.Update(cfg =>
        {
            var updated = item.Entry.NativeVoice.Clone();
            updated.GestureMode = gestureMode;
            AppIntegrationPolicy.SetNativeVoice(cfg, item.Id, updated);
        });
        RefreshEntryFromConfig(item);
        SettingsChanged?.Invoke();
    }

    [RelayCommand]
    public void ChangeNativeVoiceShortcut(AppIntegrationEntryViewModel? item)
    {
        if (item == null) return;
        string? initialShortcut = item.NativeVoiceShortcut ?? item.Entry.DefaultNativeVoicePreset?.Shortcut;
        string? picked = PickNativeVoiceShortcutHandler?.Invoke(item, initialShortcut);
        if (string.IsNullOrWhiteSpace(picked) || !ShortcutKeyParser.IsValid(picked))
            return;

        _config.Update(cfg =>
        {
            var updated = item.Entry.NativeVoice.Clone();
            updated.Shortcut = picked.Trim();
            AppIntegrationPolicy.SetNativeVoice(cfg, item.Id, updated);
        });
        RefreshEntryFromConfig(item);
        SettingsChanged?.Invoke();
    }

    private void RefreshEntryFromConfig(AppIntegrationEntryViewModel item)
    {
        var fresh = AppIntegrationPolicy.FindEntryById(_config.Current, item.Id);
        if (fresh != null)
        {
            item.UpdateEntry(fresh);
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
            string? derivedPfn = ApplicationButtonProfile.GetPackageFamilyNameFromPath(exePath);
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

        if (AppIntegrationPolicy.FindEntryMatching(_config.Current, resolvedProcess, exePath, resolvedPfn) is { } existing)
        {
            SetNotice(
                AppLocalization.Format("AppInt_Notice_AlreadyAdded", existing.DisplayName),
                AppIntegrationNoticeTone.Info);
            return false;
        }

        string resolvedName = string.IsNullOrWhiteSpace(displayName)
            ? (!string.IsNullOrEmpty(resolvedProcess) ? resolvedProcess : resolvedPfn!)
            : displayName.Trim();

        var created = new CustomApplicationIntegration
        {
            Id = Guid.NewGuid().ToString("N"),
            DisplayName = resolvedName,
            ProcessName = resolvedProcess,
            ExecutablePath = exePath,
            PackageFamilyName = resolvedPfn,
            ApplicationUserModelId = string.IsNullOrWhiteSpace(applicationUserModelId) ? null : applicationUserModelId.Trim(),
            FocusMode = AppFocusMode.Custom,
            Target = null,
            NativeVoice = new AppNativeVoiceConfiguration()
        };

        _config.Update(cfg =>
        {
            cfg.CustomAppIntegrations ??= [];
            cfg.CustomAppIntegrations.Add(created.Clone());
            cfg.CustomAppIntegrations = CustomApplicationIntegrationPolicy.Sanitize(cfg.CustomAppIntegrations);
        });

        string entryId = AppIntegrationEntry.UserId(created.Id);
        var fresh = AppIntegrationPolicy.FindEntryById(_config.Current, entryId);
        if (fresh != null)
        {
            var added = CreateEntryViewModel(fresh);
            Entries.Add(added);
            SortEntriesInPlace();
            added.IsExpanded = true;
        }

        SettingsChanged?.Invoke();
        AppLogger.Info(
            $"Added custom application integration: app={created.DisplayName}, proc={created.ProcessName}",
            "AppIntegrationViewModel");
        SetNotice(
            AppLocalization.Format("AppInt_Notice_AddedPromptRecord", created.DisplayName),
            AppIntegrationNoticeTone.Info);
        return true;
    }

    [RelayCommand]
    public async Task RecordCustomFocusAsync(AppIntegrationEntryViewModel? item)
    {
        if (item == null) return;

        if (item.IsRecording)
        {
            CancelActiveCustomOperations();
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
            var result = await _captureService.CaptureAsync(item.Entry, cts.Token);
            if (!Entries.Contains(item))
                return;

            switch (result.Status)
            {
                case CustomIntegrationCaptureStatus.SuccessUiAutomation when result.Target != null:
                case CustomIntegrationCaptureStatus.SuccessWindowCoordinate when result.Target != null:
                    bool saved = false;
                    _config.Update(cfg =>
                    {
                        saved = AppIntegrationPolicy.SaveRecordedCustomFocusTarget(cfg, item.Id, result.Target);
                    });
                    if (!saved)
                    {
                        SetNotice(AppLocalization.Get("AppInt_Test_Failed"), AppIntegrationNoticeTone.Warning);
                        break;
                    }
                    RefreshEntryFromConfig(item);
                    SettingsChanged?.Invoke();
                    string successKey = result.Status == CustomIntegrationCaptureStatus.SuccessUiAutomation
                        ? "AppInt_Notice_RecordSuccessUia"
                        : "AppInt_Notice_RecordSuccessCoord";
                    SetNotice(
                        AppLocalization.Format(successKey, item.DisplayName),
                        AppIntegrationNoticeTone.Success);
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
            if (Entries.Contains(item))
            {
                SetNotice(AppLocalization.Get("AppInt_Notice_RecordCancelled"), AppIntegrationNoticeTone.Info);
            }
        }
        finally
        {
            item.IsRecording = false;
            IsRecordingAny = Entries.Any(entry => entry.IsRecording);
            if (ReferenceEquals(_activeOperationCts, cts))
            {
                _activeOperationCts = null;
            }
            cts.Dispose();
        }
    }

    [RelayCommand]
    public async Task TestCustomFocusAsync(AppIntegrationEntryViewModel? item)
    {
        if (item == null || !item.HasCustomFocusTarget || item.IsTesting || item.IsRecording)
            return;

        CancelActiveCustomOperations();
        var cts = new CancellationTokenSource();
        _activeOperationCts = cts;
        item.IsTesting = true;
        item.TestStatusColor = "#88CCFF";
        item.TestStatusText = AppLocalization.Get("AppInt_Custom_Testing");

        try
        {
            var result = await _testFocusHandler(item.Entry, cts.Token);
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
    public void RemoveIntegration(AppIntegrationEntryViewModel? item)
    {
        if (item == null || !item.IsRemovable) return;

        if (item.IsRecording || item.IsTesting)
        {
            CancelActiveCustomOperations();
        }

        if (Entries.Remove(item))
        {
            string userId = item.Id[AppIntegrationEntry.UserIdPrefix.Length..];
            _config.Update(cfg =>
            {
                cfg.CustomAppIntegrations?.RemoveAll(c => string.Equals(c.Id, userId, StringComparison.Ordinal));
            });
            SettingsChanged?.Invoke();
            AppLogger.Info(
                $"Removed custom application integration: app={item.DisplayName}, id={item.Id}",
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
