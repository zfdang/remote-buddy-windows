// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.ViewModels;

public sealed record MappingTab(
    ButtonTrigger Trigger,
    string Label,
    string Summary,
    string Scope,
    bool Selected,
    bool Locked,
    bool AppOverride = false);
public sealed record MappingActionGroup(string Title, ActionOptionViewModel[] Items);

public partial class MappingViewModel
{
    // Browsing other actions must leave the saved behavior in effect until a replacement is chosen.
    private bool _browsing;
    private readonly List<ActionOptionViewModel> _pickerOptions = [];

    [ObservableProperty]
    private string _actionSearch = string.Empty;

    public double CategoryColumnWidth => AppLocalization.IsChinese ? 146 : 172;
    public bool Searching => !string.IsNullOrWhiteSpace(ActionSearch);
    public bool ShowOverview => HasDevices && !IsEditorOpen;
    public string DetailDescription => AppLocalization.Get(IsEditingSingleClickOnly
        ? "Mapping_SingleDescription" : "Mapping_Description");
    public string DisabledDescription => AppLocalization.Format("Mapping_DisabledDescription",
        EditingTriggerDisplayName, EditingButtonDisplayName);
    public bool CanUsePassthrough => IsEditingSingleClick && EditingButton is { } button &&
        ButtonActionCatalog.SupportsDirectPassthrough(button, SelectedDevice?.ModelType);
    public bool CanUseRepeat => ShowLongPressHoldRepeatOption && EditingSingleClick is { } single &&
        ButtonActionCatalog.CanRepeatOnHold(single);
    public string RepeatTip => AppLocalization.Get(CanUseRepeat ? "Mapping_HoldRepeatHelp" : "Mapping_RepeatNeedsClick");
    public bool ShowDisabled => !_browsing && !IsShortcutWheelEditing && IsEditingDisabled;
    public bool ShowRepeat => !_browsing && !IsShortcutWheelEditing && ShowLongPressHoldRepeatOption && IsHoldRepeatSelected;
    public bool ShowPassthrough => !_browsing && !IsShortcutWheelEditing && EditingConfiguredAction.Action == ButtonAction.DirectPassthrough &&
        CanUsePassthrough;
    public bool ShowBrowser => IsEditorOpen && ShowCategoryGrid &&
        (IsShortcutWheelEditing || (!ShowDisabled && !ShowPassthrough && !ShowRepeat));
    public bool ShowParameters => !Searching;
    public bool NoResults => Searching && VisibleActionOptions.Count == 0;

    public RemoteButton? EditorKey
    {
        get => EditingButton;
        set
        {
            if (value is { } button && button != EditingButton && EditingTrigger is { } trigger &&
                CurrentMappings.Any(m => m.Button == button))
            {
                BeginEdit(button, trigger);
                OnPropertyChanged();
            }
        }
    }

    public IReadOnlyList<MappingTab> GestureTabs
    {
        get
        {
            if (EditingButton is not { } key) return [];
            return new[] { ButtonTrigger.SingleClick, ButtonTrigger.DoubleClick, ButtonTrigger.LongPress }
                .Where(t => t == ButtonTrigger.SingleClick || ShowSecondaryTriggerTabs)
                .Select(t =>
                {
                    var locked = IsGestureLockedByDirectPassthrough(key, t);
                    var label = AppLocalization.Get(t switch
                    {
                        ButtonTrigger.DoubleClick => "Trigger_Double",
                        ButtonTrigger.LongPress => "Trigger_Long",
                        _ => "Trigger_Single"
                    });
                    bool appOverride = !locked && IsApplicationMapping && ActiveApplicationProfile!.OverridesTrigger(key, t);
                    var scope = locked || !IsApplicationMapping ? "" : AppLocalization.Get(
                        appOverride ? "Mapping_AppOnly" : "Mapping_Inherited");
                    var summary = locked ? AppLocalization.Get("Mapping_Locked") : GetActionSummary(key, t, detailed: true);
                    return new MappingTab(t, label, summary, scope, EditingTrigger == t, locked, appOverride);
                }).ToArray();
        }
    }

    // A locked tab is a read-only view of the saved gesture. It must never open an editor.
    [RelayCommand]
    public void ViewGesture(ButtonTrigger trigger)
    {
        if (EditingButton is not { } key || trigger == EditingTrigger) return;
        if (!IsGestureLockedByDirectPassthrough(key, trigger))
        {
            SwitchEditingTrigger(trigger);
            return;
        }
        if (IsEditingSingleClickOnly || !MayLeaveForm()) return;
        ResetBrowser();
        EditingTrigger = trigger;
        NotifyEditorProperties();
    }

    public string RetainedGestureSummary => IsDirectPassthroughLockActive &&
        EditingButton is { } key && EditingTrigger is { } trigger
        ? AppLocalization.Get("Mapping_Retained") + " · " + ButtonActionCatalog.FormatActionSummary(
            key, trigger, GetConfiguredAction(key, trigger), ConfiguredButtonAction.Disabled,
            ResolveCustomApplicationName, detailed: true, modelType: SelectedDevice?.ModelType,
            voiceModes: _config.Current.VoiceInputModes)
        : "";

    public string RestoreSummary
    {
        get
        {
            if (EditingButton is not { } key || EditingTrigger is not { } trigger || SelectedDevice == null) return "";
            var fallback = FallbackAction(SelectedDevice, key, trigger);
            string summary = IsShortcutWheelEditing
                ? ShortcutWheel.FormatLabel(key, fallback, ResolveCustomApplicationName,
                    SelectedDevice.ModelType, _config.Current.VoiceInputModes)
                : ButtonActionCatalog.FormatActionSummary(
                    key, trigger, fallback, ConfiguredButtonAction.Disabled, ResolveCustomApplicationName,
                    voiceModes: _config.Current.VoiceInputModes);
            return RestoreEditingActionLabel + " · " + summary;
        }
    }

    private ConfiguredButtonAction FallbackAction(RemoteDevice device, RemoteButton key, ButtonTrigger trigger)
    {
        if (IsShortcutWheelEditing)
        {
            var defaults = ShortcutWheel.Defaults(device.ModelType);
            return defaults.TryGetValue(key, out var wheelDefault) ? wheelDefault : ConfiguredButtonAction.Disabled;
        }
        return IsApplicationMapping
            ? device.ResolveButtonMapping(key, null)?.GetConfiguredAction(trigger) ?? ConfiguredButtonAction.Disabled
            : RemoteDevice.GetDefaultAction(device.ModelType, key, trigger);
    }

    public IEnumerable<CategoryFilterItemViewModel> ActionCategories =>
        VisibleCategories.Where(c => c.Category != ButtonActionCategory.DirectPassthrough);

    public IEnumerable<ActionOptionViewModel> PresetOptions => !Searching && SelectedCategory == ButtonActionCategory.Applications
        ? VisibleActionOptions.Where(o => o.Action != ButtonAction.OpenCustomApplication) : [];

    public IEnumerable<MappingActionGroup> ActionGroups => VisibleActionOptions
        .Where(o => Searching || SelectedCategory != ButtonActionCategory.Applications || o.Action == ButtonAction.OpenCustomApplication)
        .Where(o => o.Action != ButtonAction.DirectPassthrough)
        .GroupBy(o => Searching ? ButtonActionCatalog.GetCategoryDisplayName(ButtonActionCatalog.GetCategory(o.Action))
            : GroupTitle(o.Action))
        .Select(g => new MappingActionGroup(g.Key, g.ToArray()));

    private static string GroupTitle(ButtonAction action) => ButtonActionCatalog.GetCategory(action) switch
    {
        ButtonActionCategory.BasicKeys => AppLocalization.Get(action switch
        {
            ButtonAction.ReturnKey or ButtonAction.ShiftReturn or ButtonAction.CommandReturn or ButtonAction.Space
                or ButtonAction.Tab or ButtonAction.Escape => "Mapping_GroupInput",
            ButtonAction.Refresh or ButtonAction.CloseWindow or ButtonAction.QuitApp
                or ButtonAction.MinimizeWindow => "Mapping_GroupWindows",
            ButtonAction.ArrowLeft or ButtonAction.ArrowRight or ButtonAction.ArrowUp or ButtonAction.ArrowDown or
                ButtonAction.ScrollDown or ButtonAction.ScrollUp or ButtonAction.ScrollUpAtPointer or
                ButtonAction.ScrollDownAtPointer or ButtonAction.PageDown or ButtonAction.PageUp
                => "Mapping_GroupNavigation",
            _ => "Mapping_GroupEdit"
        }),
        ButtonActionCategory.SystemAndMedia => AppLocalization.Get(action switch
        {
            ButtonAction.PlayPause or ButtonAction.PreviousTrack or ButtonAction.NextTrack or ButtonAction.VolumeUp or
                ButtonAction.VolumeDown or ButtonAction.VolumeMute => "Mapping_GroupMedia",
            _ => "Mapping_GroupSystem"
        }),
        _ => ""
    };

    [RelayCommand]
    private void BrowseActions()
    {
        if (!IsEditorOpen || IsDirectPassthroughLockActive || ShowBrowser) return;
        _browsing = true;
        SelectCategory(ButtonActionCategory.BasicKeys);
    }

    [RelayCommand]
    private void ClearActionSearch() => ActionSearch = string.Empty;

    partial void OnActionSearchChanged(string value)
    {
        FilterPickerOptions();
        OnPropertyChanged(nameof(Searching));
        OnPropertyChanged(nameof(ShowParameters));
        OnPropertyChanged(nameof(ShowGenericActionGrid));
        OnPropertyChanged(nameof(ShowPhraseActionRow));
    }

    // Search the already loaded actions. Never enumerate installed applications on each keystroke.
    private void FilterPickerOptions()
    {
        static string Normalize(string text) => text.Replace(" ", "").Replace("+", "");
        string query = Normalize(ActionSearch.Trim());
        bool Matches(string? text) => text != null && Normalize(text).Contains(query, StringComparison.OrdinalIgnoreCase);
        VisibleActionOptions.Clear();
        foreach (var option in _pickerOptions)
        {
            if (Searching
                ? option.Action != ButtonAction.DirectPassthrough &&
                  (Matches(option.DisplayName) || Matches(option.ShortcutBadge) || Matches(option.Action.ToString()) ||
                   (option.Action == ButtonAction.SelectVoiceMode &&
                    _config.Current.VoiceInputModes.Entries.Any(mode => Matches(mode.DisplayName))))
                : ButtonActionCatalog.GetCategory(option.Action) == SelectedCategory)
                VisibleActionOptions.Add(option);
        }
        OnPropertyChanged(nameof(ActionGroups));
        OnPropertyChanged(nameof(PresetOptions));
        OnPropertyChanged(nameof(NoResults));
        OnPropertyChanged(nameof(PhraseOpenOption));
        OnPropertyChanged(nameof(PhraseSnippetOption));
        OnPropertyChanged(nameof(HasPhraseOpenOption));
        OnPropertyChanged(nameof(HasPhraseSnippetOption));
        OnPropertyChanged(nameof(PhraseWheelOption));
        OnPropertyChanged(nameof(HasPhraseWheelOption));
    }

    private void ResetBrowser()
    {
        _browsing = false;
        _edit = null;
        ActionSearch = string.Empty;
    }

    private void NotifyDetailProperties()
    {
        OnPropertyChanged(nameof(ShowOverview));
        OnPropertyChanged(nameof(EditorKey));
        OnPropertyChanged(nameof(ShowEditorOverrideBadge));
        OnPropertyChanged(nameof(DetailDescription));
        OnPropertyChanged(nameof(DisabledDescription));
        OnPropertyChanged(nameof(GestureTabs));
        OnPropertyChanged(nameof(RetainedGestureSummary));
        OnPropertyChanged(nameof(RestoreSummary));
        OnPropertyChanged(nameof(CanUsePassthrough));
        OnPropertyChanged(nameof(CanUseRepeat));
        OnPropertyChanged(nameof(RepeatTip));
        OnPropertyChanged(nameof(ShowBrowser));
        OnPropertyChanged(nameof(ShowDisabled));
        OnPropertyChanged(nameof(ShowPassthrough));
        OnPropertyChanged(nameof(ShowRepeat));
        OnPropertyChanged(nameof(ShowShortcutWheelEditor));
        OnPropertyChanged(nameof(ShowDetailHeader));
    }
}
