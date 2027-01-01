// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.ViewModels;

public partial class MappingViewModel
{
    // Field editors write to an isolated gesture. The live mapping changes once, on Apply.
    private sealed record ParameterEdit(RemoteDevice Device, ApplicationButtonProfile? Scope,
        RemoteButton Button, ButtonTrigger Trigger, ConfiguredButtonAction Original,
        ConfiguredButtonAction Initial, MappingGestureViewModel Field)
    {
        public CustomApplicationProfile? PendingApplication { get; set; }
    }

    private ParameterEdit? _edit;
    internal Func<bool>? ConfirmDiscard { get; set; }

    private static bool HasParameters(ButtonAction action) => action is ButtonAction.CustomShortcut
        or ButtonAction.CustomShortcutSequence or ButtonAction.OpenCustomApplication
        or ButtonAction.TextSnippet or ButtonAction.OpenUrl or ButtonAction.SelectVoiceMode
        or ButtonAction.ScrollUp or ButtonAction.ScrollDown;

    public bool ShowScrollEditor => !IsDirectPassthroughLockActive && !IsNativeKeyboardLocked &&
        SelectedCategory == ButtonActionCategory.BasicKeys &&
        _edit?.Field.Action is ButtonAction.ScrollUp or ButtonAction.ScrollDown;

    public int ScrollTargetIndex
    {
        get => _edit?.Field.Configured.ScrollAtPointer == true ? 1 : 0;
        set
        {
            if (!ShowScrollEditor || _edit is not { } edit || value is not (0 or 1) || value == ScrollTargetIndex)
                return;
            var next = edit.Field.Configured.Clone();
            next.ScrollAtPointer = value == 1;
            edit.Field.SetConfigured(next);
            OnPropertyChanged();
        }
    }

    public bool ShowVoiceModeEditor => !IsDirectPassthroughLockActive && !IsNativeKeyboardLocked &&
        SelectedCategory == ButtonActionCategory.Voice &&
        _edit?.Field.Action == ButtonAction.SelectVoiceMode;

    public string[] VoiceModeChoices => _config.Current.VoiceInputModes.Entries
        .Select((mode, index) => $"{index + 1} · {mode.DisplayName}").ToArray();

    public bool HasVoiceModeChoices => _config.Current.VoiceInputModes.Entries.Count > 0;
    public bool ShowVoiceModePlaceholder => TargetVoiceModeIndex < 0;
    public string VoiceModePlaceholder => AppLocalization.Get(
        _edit?.Field.Configured.VoiceModeIndex == null ? "VoiceMode_Choose" : "VoiceMode_Unavailable");

    public int TargetVoiceModeIndex
    {
        get => _edit?.Field.Configured.VoiceModeIndex is int index &&
            index >= 0 && index < _config.Current.VoiceInputModes.Entries.Count ? index : -1;
        set
        {
            if (!ShowVoiceModeEditor || _edit is not { } edit || value == TargetVoiceModeIndex ||
                value < 0 || value >= _config.Current.VoiceInputModes.Entries.Count) return;
            var next = edit.Field.Configured.Clone();
            next.VoiceModeIndex = value;
            edit.Field.SetConfigured(next);
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowVoiceModePlaceholder));
            OnPropertyChanged(nameof(VoiceModePlaceholder));
        }
    }

    private void StartForm(ButtonAction action)
    {
        if (!HasParameters(action) || EditingButton is not { } key || EditingTrigger is not { } trigger ||
            SelectedDevice is not { } device || GetSavedGesture() is not { } saved) return;
        var original = saved.Configured.Clone();
        var initial = original.Action == action ? original.Clone() : new ConfiguredButtonAction { Action = action };
        var isolated = new ButtonMapping { Button = key };
        isolated.SetConfiguredAction(trigger, initial);
        _edit = new(device, ActiveApplicationProfile, key, trigger, original, initial,
            new MappingGestureViewModel(isolated, trigger, NotifyForm));
    }

    public bool HasFieldChanges => _edit is { } edit && (edit.PendingApplication != null ||
        !edit.Initial.Equals(edit.Field.Configured) ||
        HasShortcutError || (edit.Field.Action == ButtonAction.CustomShortcutSequence &&
        (!TryParseValidSequenceCustomDelay(out var delay) || delay != SequenceEffectiveDelayMs)));

    public bool ShowFormFooter => _edit is { } edit && (HasFieldChanges || edit.Initial.Action != edit.Original.Action);

    private bool MatchesDestination(ParameterEdit edit) =>
        ReferenceEquals(SelectedDevice, edit.Device) && ReferenceEquals(ActiveApplicationProfile, edit.Scope) &&
        EditingButton == edit.Button && EditingTrigger == edit.Trigger && !IsDirectPassthroughLockActive &&
        _config.Current.Devices.Contains(edit.Device) &&
        (edit.Scope == null || edit.Device.ApplicationButtonProfiles.Contains(edit.Scope)) &&
        edit.Original.Equals(GetSavedGesture()?.Configured);

    public bool CanApplyForm => _edit is { } edit && MatchesDestination(edit) && ShowFormFooter &&
        !HasShortcutError && edit.Field.Action switch
        {
            ButtonAction.CustomShortcutSequence => edit.Field.IsConfigured && CanApplySequenceCustomDelay,
            ButtonAction.SelectVoiceMode => TargetVoiceModeIndex >= 0,
            ButtonAction.OpenUrl => IsUrlValid,
            ButtonAction.OpenCustomApplication => HasSelectedCustomApplication,
            _ => edit.Field.IsConfigured
        };

    public string FormSummary => _edit is not { } edit ? "" : !MatchesDestination(edit)
        ? AppLocalization.Get("Mapping_Conflict")
        : $"{AppLocalization.Get("Mapping_Pending")} · {EditingButtonDisplayName} · {EditingTriggerDisplayName} → " +
          (edit.Field.Action == ButtonAction.SelectVoiceMode
              ? ButtonActionCatalog.VoiceModeSummary(edit.Field.Configured.VoiceModeIndex, _config.Current.VoiceInputModes)
              : edit.PendingApplication?.DisplayName ??
                ButtonActionCatalog.FormatFeedbackActionName(edit.Field.Configured, ResolveCustomApplicationName));

    private void NotifyForm()
    {
        OnPropertyChanged(nameof(ShowFormFooter));
        OnPropertyChanged(nameof(CanApplyForm));
        OnPropertyChanged(nameof(FormSummary));
    }

    partial void OnSequenceCustomDelayInputChanged(string value) => NotifyForm();
    partial void OnShortcutValidationErrorChanged(string value) => NotifyForm();

    internal bool MayLeaveForm() => !HasFieldChanges || ConfirmDiscard?.Invoke() != false;

    [RelayCommand]
    public void ApplyForm()
    {
        if (!CanApplyForm || _edit is not { } edit || GetSavedGesture() is not { } saved) return;
        var value = edit.Field.Configured.Clone();
        if (value.Action == ButtonAction.CustomShortcutSequence && TryParseValidSequenceCustomDelay(out int delay))
            value.SecondaryShortcutDelayMs = ShortcutSequenceDelayPolicy.StoredValue(delay, value.Action);
        if (edit.PendingApplication is { } pending)
        {
            // The mapping callback persists the profile and its reference together.
            _config.Update(cfg =>
            {
                var existing = cfg.CustomApplications.FirstOrDefault(app => app.Id == pending.Id);
                if (existing == null) cfg.CustomApplications.Add(pending);
                else existing.ApplicationUserModelId = pending.ApplicationUserModelId;
            }, save: false);
        }
        _edit = null;
        saved.SetConfigured(value);
        BeginEdit(edit.Button, edit.Trigger);
    }

    [RelayCommand]
    public void CancelForm()
    {
        if (_edit == null) return;
        _edit = null;
        // Links opens a form automatically. Avoid immediately recreating the cancelled draft.
        var saved = EditingConfiguredAction.Action;
        var category = SelectedCategory;
        if (category == ButtonActionCategory.Links && saved != ButtonAction.OpenUrl)
            category = _browsing ? ButtonActionCategory.BasicKeys : ButtonActionCatalog.GetCategory(saved);
        SelectCategory(category);
    }

    internal void HandleEscape()
    {
        if (ActionSearch.Length > 0) ActionSearch = string.Empty;
        else if (ShowFormFooter)
        {
            if (MayLeaveForm()) CancelForm();
        }
        else ReturnToOverview();
    }

    [RelayCommand]
    private void ReturnToOverview()
    {
        if (MayLeaveForm()) CloseEditor();
    }

    // A cancelled change must restore the previous selection in the detail pickers.
    public RemoteDevice? DetailDevice
    {
        get => SelectedDevice;
        set
        {
            if (value != null && value != SelectedDevice && MayLeaveForm()) SelectedDevice = value;
            OnPropertyChanged();
        }
    }

    public MappingApplicationScope? DetailScope
    {
        get => SelectedApplicationScope;
        set
        {
            if (value != null && value != SelectedApplicationScope && MayLeaveForm()) SelectedApplicationScope = value;
            OnPropertyChanged();
        }
    }
}
