// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.App.Resources;
using RemoteBuddy.App.Services;
using RemoteBuddy.App.Views;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.ViewModels;

public sealed record PassthroughKeyOption(byte Usage, string DisplayName);

public sealed class CategoryFilterItemViewModel
{
    public ButtonActionCategory Category { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Glyph => Category switch
    {
        ButtonActionCategory.BasicKeys => "\uE765",
        ButtonActionCategory.Custom => "\uE756",
        ButtonActionCategory.Voice => "\uE720",
        ButtonActionCategory.CommonPhrases => "\uE8BD",
        ButtonActionCategory.Applications => "\uE71D",
        ButtonActionCategory.Links => "\uE71B",
        _ => "\uE767"
    };
    public bool IsSelected { get; init; }
}

public sealed class DelayPresetItemViewModel
{
    public int DelayMs { get; init; }
    public string Label => $"{DelayMs} ms";
    public bool IsSelected { get; init; }
}

public sealed partial class ActionOptionViewModel : ObservableObject
{
    public ButtonAction Action { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShortcutBadge))]
    private string? _shortcutBadge;
    public bool HasShortcutBadge => !string.IsNullOrEmpty(ShortcutBadge);
    public bool IsSelected { get; init; }
    public bool IsAvailable { get; init; } = true;
}

public sealed class CustomApplicationItemViewModel
{
    public string Id { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string ExecutablePath { get; init; } = string.Empty;
    public bool IsSelected { get; init; }
    public bool IsPending { get; init; }
    public bool IsInstalled { get; init; } = true;
    public string Label => IsInstalled
        ? DisplayName
        : DisplayName + AppLocalization.Get("Mapping_NotInstalledSuffix");
}

public partial class MappingGestureViewModel : ObservableObject
{
    private readonly ButtonMapping _mapping;
    private readonly ButtonTrigger _trigger;
    private readonly Action? _onModified;
    private ConfiguredButtonAction _configured;

    public ConfiguredButtonAction Configured => _configured;

    public ButtonAction Action
    {
        get => _configured.Action;
        set
        {
            if (_configured.Action == value) return;
            _configured.Action = value;
            Commit();
        }
    }

    public string Shortcut
    {
        get => _configured.Shortcut ?? string.Empty;
        set
        {
            string normalized = value?.Trim() ?? string.Empty;
            if (ButtonActionCatalog.UsesShortcut(Action) && !string.IsNullOrEmpty(normalized) &&
                !NativeInputSender.TryParseShortcut(normalized, out _, out _))
            {
                ShortcutValidationError = AppLocalization.Format("Mapping_ShortcutUnrecognizedFull", normalized);
                return;
            }
            ShortcutValidationError = string.Empty;
            _configured.Shortcut = string.IsNullOrEmpty(normalized) ? null : normalized;
            Commit();
        }
    }

    public string Text
    {
        get => _configured.Text ?? string.Empty;
        set
        {
            _configured.Text = string.IsNullOrEmpty(value) ? null : value;
            Commit();
        }
    }

    public string Url
    {
        get => _configured.Url ?? string.Empty;
        set
        {
            _configured.Url = CustomActionUrlPolicy.NormalizedInput(value);
            Commit();
        }
    }

    public string? ApplicationProfileId
    {
        get => _configured.ApplicationProfileId;
        set
        {
            _configured.ApplicationProfileId = string.IsNullOrWhiteSpace(value) ? null : value;
            Commit();
        }
    }

    public string Arguments
    {
        get => _configured.Arguments ?? string.Empty;
        set
        {
            _configured.Arguments = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            Commit();
        }
    }

    private string _shortcutValidationError = string.Empty;
    public string ShortcutValidationError
    {
        get => _shortcutValidationError;
        private set
        {
            if (SetProperty(ref _shortcutValidationError, value))
            {
                OnPropertyChanged(nameof(HasShortcutError));
            }
        }
    }

    public bool HasShortcutError => !string.IsNullOrEmpty(ShortcutValidationError);

    public bool ShowRepeatNeedsClickWarning =>
        _trigger == ButtonTrigger.LongPress &&
        Action == ButtonAction.RepeatSingleClick &&
        !HasConfiguredSingleClick();

    public bool IsConfigured => _configured.Action switch
    {
        ButtonAction.Disabled or ButtonAction.DirectPassthrough => false,
        ButtonAction.CustomShortcut => !string.IsNullOrWhiteSpace(_configured.Shortcut),
        ButtonAction.CustomShortcutSequence => !string.IsNullOrWhiteSpace(_configured.Shortcut) && !string.IsNullOrWhiteSpace(_configured.SecondaryShortcut),
        ButtonAction.SelectVoiceMode => _configured.VoiceModeIndex is >= 0 and < VoiceInputModes.Limit,
        ButtonAction.OpenUrl => !string.IsNullOrWhiteSpace(_configured.Url),
        ButtonAction.OpenCustomApplication => !string.IsNullOrWhiteSpace(_configured.ApplicationProfileId),
        ButtonAction.TextSnippet => !string.IsNullOrWhiteSpace(_configured.Text),
        _ => true
    };

    public string DisplaySummary => ButtonActionCatalog.FormatActionSummary(
        _mapping.Button,
        _trigger,
        _configured,
        _mapping.GetConfiguredAction(ButtonTrigger.SingleClick));

    public MappingGestureViewModel(ButtonMapping mapping, ButtonTrigger trigger, Action? onModified)
    {
        _mapping = mapping;
        _trigger = trigger;
        _onModified = onModified;
        _configured = mapping.GetConfiguredAction(trigger).Clone();
    }

    public void SetConfigured(ConfiguredButtonAction configured)
    {
        ShortcutValidationError = string.Empty;
        _configured = configured.Clone();
        Commit();
    }

    public void Clear()
    {
        ShortcutValidationError = string.Empty;
        _configured = ConfiguredButtonAction.Disabled;
        Commit();
    }

    internal void NotifyRepeatDependencyChanged() => OnPropertyChanged(nameof(ShowRepeatNeedsClickWarning));

    internal void RefreshLocalization() => OnPropertyChanged(nameof(DisplaySummary));

    private bool HasConfiguredSingleClick()
    {
        var single = _mapping.GetConfiguredAction(ButtonTrigger.SingleClick);
        return ButtonActionCatalog.CanRepeatOnHold(single);
    }

    private void Commit()
    {
        _configured.Normalize();
        _mapping.SetConfiguredAction(_trigger, _configured);
        OnPropertyChanged(nameof(Action));
        OnPropertyChanged(nameof(Shortcut));
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(Url));
        OnPropertyChanged(nameof(ApplicationProfileId));
        OnPropertyChanged(nameof(Arguments));
        OnPropertyChanged(nameof(IsConfigured));
        OnPropertyChanged(nameof(DisplaySummary));
        OnPropertyChanged(nameof(ShowRepeatNeedsClickWarning));
        _onModified?.Invoke();
    }
}

public partial class MappingItemViewModel : ObservableObject
{
    private readonly Action? _onModified;
    private bool _suppressModified;

    public ButtonMapping Source { get; }
    public string OwnerDeviceId { get; }
    public RemoteButton Button => Source.Button;
    internal static string GetButtonGlyph(RemoteButton button) => button switch
    {
        RemoteButton.Power => "⏻",
        RemoteButton.Up => "⌃",
        RemoteButton.Down => "⌄",
        RemoteButton.Left => "‹",
        RemoteButton.Right => "›",
        RemoteButton.Ok => "◎",
        RemoteButton.Back => "↩",
        RemoteButton.Home => "⌂",
        RemoteButton.Menu => "≡",
        RemoteButton.VolumeUp => "🔊",
        RemoteButton.VolumeDown => "🔉",
        RemoteButton.LiveTv => "📺",
        RemoteButton.Mute => "🔇",
        RemoteButton.YouTube => "Y",
        RemoteButton.Netflix => "N",
        RemoteButton.Input => "IN",
        RemoteButton.Custom => "★",
        RemoteButton.PlayPause => "⏯",
        RemoteButton.PageUp => "⇞",
        RemoteButton.PageDown => "⇟",
        RemoteButton.Delete => "⌫",
        _ => RemoteButtonMetadata.GetShortGlyph(button)
    };

    public string ButtonGlyph => GetButtonGlyph(Button);
    public FrameworkElement ButtonIcon => RemoteButtonIcons.Create(Button, 18, UiTheme.Brush("#FFFFFF"));
    public string ButtonName => GetButtonDisplayName(Button);

    public MappingGestureViewModel SingleClick { get; }
    public MappingGestureViewModel DoubleClick { get; }
    public MappingGestureViewModel LongPress { get; }

    public string SingleClickSummary => SingleClick.DisplaySummary;
    public string DoubleClickSummary => DoubleClick.DisplaySummary;
    public string LongPressSummary => LongPress.DisplaySummary;

    public MappingItemViewModel(ButtonMapping source, Action? onModified = null, string ownerDeviceId = "")
    {
        Source = source;
        OwnerDeviceId = ownerDeviceId;
        _onModified = onModified;
        SingleClick = new MappingGestureViewModel(source, ButtonTrigger.SingleClick, WrapModified);
        DoubleClick = new MappingGestureViewModel(source, ButtonTrigger.DoubleClick, WrapModified);
        LongPress = new MappingGestureViewModel(source, ButtonTrigger.LongPress, WrapModified);
    }

    private void WrapModified()
    {
        if (_suppressModified) return;
        OnPropertyChanged(nameof(SingleClickSummary));
        OnPropertyChanged(nameof(DoubleClickSummary));
        OnPropertyChanged(nameof(LongPressSummary));
        LongPress?.NotifyRepeatDependencyChanged();
        _onModified?.Invoke();
    }

    public MappingGestureViewModel GetGesture(ButtonTrigger trigger) => trigger switch
    {
        ButtonTrigger.SingleClick => SingleClick,
        ButtonTrigger.DoubleClick => DoubleClick,
        ButtonTrigger.LongPress => LongPress,
        _ => throw new ArgumentOutOfRangeException(nameof(trigger))
    };

    public void Clear()
    {
        _suppressModified = true;
        try
        {
            SingleClick.Clear();
            DoubleClick.Clear();
            LongPress.Clear();
        }
        finally
        {
            _suppressModified = false;
        }
        WrapModified();
    }

    internal void RefreshLocalization()
    {
        OnPropertyChanged(nameof(ButtonName));
        SingleClick.RefreshLocalization();
        DoubleClick.RefreshLocalization();
        LongPress.RefreshLocalization();
        OnPropertyChanged(nameof(SingleClickSummary));
        OnPropertyChanged(nameof(DoubleClickSummary));
        OnPropertyChanged(nameof(LongPressSummary));
    }

    public static string GetButtonDisplayName(RemoteButton button) =>
        RemoteButtonMetadata.GetDisplayName(button);
}

public partial class MappingViewModel : ObservableObject
{
    private readonly ConfigService _config;
    private readonly Action<WizardMode>? _openWizard;
    private readonly Action<string>? _navigate;
    private readonly Func<bool> _isAdministrator;
    private readonly Dictionary<string, List<MappingItemViewModel>> _drafts = new();
    private readonly HashSet<RemoteButton> _activeButtons = new();
    private MappingGestureViewModel? _wheelGesture;
    private RemoteButton? _wheelGestureButton;
    private string? _wheelGestureDeviceId;
    private IReadOnlySet<PresetApplication>? _installedAppsOverride;
    private Func<CustomApplicationProfile, bool>? _isCustomApplicationInstalledOverride;

    public int MappingRevision { get; private set; }

    [ObservableProperty]
    private ObservableCollection<MappingItemViewModel> _currentMappings = new();

    public ObservableCollection<RemoteDevice> Devices { get; } = new();
    public bool HasDevices => Devices.Count > 0;

    [ObservableProperty]
    private RemoteDevice? _selectedDevice;

    [ObservableProperty]
    private MappingItemViewModel? _selectedMapping;

    private bool _isVoiceActive;
    public bool IsVoiceActive
    {
        get => _isVoiceActive;
        set
        {
            if (SetProperty(ref _isVoiceActive, value))
            {
                CanvasStateChanged?.Invoke();
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditorOpen))]
    [NotifyPropertyChangedFor(nameof(EditingButtonDisplayName))]
    [NotifyPropertyChangedFor(nameof(CanRestoreEditingDefault))]
    [NotifyPropertyChangedFor(nameof(ShowSecondaryTriggerTabs))]
    private RemoteButton? _editingButton;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditorOpen))]
    [NotifyPropertyChangedFor(nameof(EditingTriggerDisplayName))]
    [NotifyPropertyChangedFor(nameof(IsEditingSingleClick))]
    [NotifyPropertyChangedFor(nameof(IsEditingDoubleClick))]
    [NotifyPropertyChangedFor(nameof(IsEditingLongPress))]
    [NotifyPropertyChangedFor(nameof(CanRestoreEditingDefault))]
    [NotifyPropertyChangedFor(nameof(ShowClearEditingAction))]
    [NotifyPropertyChangedFor(nameof(CanClearEditingAction))]
    [NotifyPropertyChangedFor(nameof(ClearEditingActionLabel))]
    [NotifyPropertyChangedFor(nameof(ClearEditingActionToolTip))]
    private ButtonTrigger? _editingTrigger;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditorOpen))]
    [NotifyPropertyChangedFor(nameof(ShowOverview))]
    [NotifyPropertyChangedFor(nameof(ShowShortcutWheelEditor))]
    [NotifyPropertyChangedFor(nameof(ShowDetailHeader))]
    [NotifyPropertyChangedFor(nameof(WheelSelectedButton))]
    private bool _isShortcutWheelEditing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WheelSelectedButton))]
    private RemoteButton? _editingWheelButton;

    [ObservableProperty]
    private ButtonActionCategory _selectedCategory = ButtonActionCategory.BasicKeys;

    [ObservableProperty]
    private string _customShortcutInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShortcutError))]
    private string _shortcutValidationError = string.Empty;

    [ObservableProperty]
    private string _urlInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUrlTestFeedback))]
    private string _urlTestFeedback = string.Empty;

    [ObservableProperty]
    private bool _isUrlTestSuccess;

    [ObservableProperty]
    private string _snippetInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCustomApplicationArgumentsInput))]
    private string _customApplicationArgumentsInput = string.Empty;

    [ObservableProperty]
    private bool _isCustomApplicationArgumentsExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSequenceDelayHighlighted))]
    private bool _isSequenceDelayExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApplySequenceCustomDelay))]
    [NotifyPropertyChangedFor(nameof(IsSequenceCustomDelayInvalid))]
    private string _sequenceCustomDelayInput = "0";

    public ObservableCollection<CategoryFilterItemViewModel> VisibleCategories { get; } = new();
    public ObservableCollection<ActionOptionViewModel> VisibleActionOptions { get; } = new();
    public ObservableCollection<CustomApplicationItemViewModel> CustomApplications { get; } = new();
    public ObservableCollection<DelayPresetItemViewModel> SequenceDelayPresets { get; } = new();

    // Rebuilding the ComboBox ItemsSource on every setter call re-triggers TwoWay SelectedValue
    // binding and caused an infinite save loop / crash. Cache until the edited button or language changes.
    private IReadOnlyList<PassthroughKeyOption>? _passthroughKeyOptionsCache;
    private RemoteButton? _passthroughKeyOptionsButton;
    private string? _passthroughKeyOptionsLanguage;
    private bool _updatingPassthroughKeyUsage;

    // The common-phrase category is laid out as two groups instead of the plain action grid.
    public ActionOptionViewModel? PhraseOpenOption =>
        VisibleActionOptions.FirstOrDefault(option => option.Action == ButtonAction.OpenCommonPhrases);
    public ActionOptionViewModel? PhraseSnippetOption =>
        VisibleActionOptions.FirstOrDefault(option => option.Action == ButtonAction.TextSnippet);
    public bool HasPhraseOpenOption => PhraseOpenOption != null;
    public bool HasPhraseSnippetOption => PhraseSnippetOption != null;
    public ActionOptionViewModel? PhraseWheelOption =>
        VisibleActionOptions.FirstOrDefault(option => option.Action == ButtonAction.OpenShortcutWheel);
    public bool HasPhraseWheelOption => PhraseWheelOption != null;

    public bool ShowShortcutWheelEditor => IsEditorOpen && IsShortcutWheelEditing;
    public bool ShowDetailHeader => IsEditorOpen && !IsShortcutWheelEditing;
    public RemoteButton? WheelSelectedButton => IsShortcutWheelEditing ? EditingWheelButton : null;
    public string ShortcutWheelModeTitle => AppLocalization.Get("Wheel_Edit");
    public string ShortcutWheelScopeLabel => AppLocalization.Get("Wheel_Scope");
    public string ShortcutWheelSelectedRemoteText => SelectedDevice == null
        ? string.Empty
        : AppLocalization.Format("CommonPhrases_SelectedRemote", SelectedDevice.DisplayName);
    public IReadOnlyList<RemoteButton> WheelButtons =>
        SelectedDevice == null ? [] : ShortcutWheel.Buttons(SelectedDevice.ModelType);
    public IReadOnlyDictionary<RemoteButton, string> WheelLabels
    {
        get
        {
            var labels = new Dictionary<RemoteButton, string>();
            if (SelectedDevice is not { } device) return labels;
            foreach (var (button, action) in device.WheelActions)
            {
                labels[button] = ButtonActionCatalog.FormatActionSummary(
                    button,
                    ButtonTrigger.SingleClick,
                    action,
                    action,
                    ResolveCustomApplicationName,
                    detailed: false,
                    device.ModelType,
                    _config.Current.VoiceInputModes);
            }
            return labels;
        }
    }

    public IReadOnlySet<RemoteButton> ActiveButtons => _activeButtons;

    internal event Action<RemoteButton>? HardwareButtonPressed;
    internal event Action? CanvasStateChanged;
    internal event Action<ButtonAction, string?, bool>? RequestOpenShortcutPicker;
    internal event Action? MappingsChanged;

    public bool IsEditorOpen => EditingButton.HasValue && EditingTrigger.HasValue;
    public bool HasShortcutError => !string.IsNullOrEmpty(ShortcutValidationError);
    public bool HasUrlTestFeedback => !string.IsNullOrEmpty(UrlTestFeedback);
    public bool IsSingleClickOnlyButton(RemoteButton button) =>
        SelectedDevice != null && RemoteDevice.IsSingleClickOnlyButton(SelectedDevice.ModelType, button);
    public bool IsGestureLockedByDirectPassthrough(RemoteButton button, ButtonTrigger trigger) =>
        trigger != ButtonTrigger.SingleClick &&
        GetConfiguredAction(button, ButtonTrigger.SingleClick).Action == ButtonAction.DirectPassthrough;
    public bool CanEditGesture(RemoteButton button, ButtonTrigger trigger) =>
        (!IsSingleClickOnlyButton(button) || trigger == ButtonTrigger.SingleClick) &&
        !IsGestureLockedByDirectPassthrough(button, trigger);
    public bool IsEditingSingleClickOnly => EditingButton is { } btn && IsSingleClickOnlyButton(btn);
    public bool ShowSecondaryTriggerTabs =>
        EditingButton is { } btn && !IsSingleClickOnlyButton(btn);
    public bool CanSelectDoubleClick =>
        EditingButton is { } btn && CanEditGesture(btn, ButtonTrigger.DoubleClick);
    public bool CanSelectLongPress =>
        EditingButton is { } btn && CanEditGesture(btn, ButtonTrigger.LongPress);
    public bool IsNativeKeyboardLocked => false;
    public bool CanRestoreEditingDefault => ShowRestoreEditingDefault &&
        (IsApplicationMapping || (SelectedDevice is { } device && EditingButton is { } key &&
         EditingTrigger is { } trigger && !GetConfiguredAction(key, trigger).Equals(FallbackAction(device, key, trigger))));

    public bool ShowRestoreEditingDefault =>
        !IsNativeKeyboardLocked && !IsDirectPassthroughLockActive && EditingButton is { } button && EditingTrigger is { } trigger &&
        (!IsSingleClickOnlyButton(button) || trigger == ButtonTrigger.SingleClick) &&
        (ActiveApplicationProfile is { } profile
            ? profile.OverridesTrigger(button, trigger)
            : trigger is ButtonTrigger.SingleClick or ButtonTrigger.LongPress);
    // Always show the Clear button when editing a trigger that is not locked by DirectPassthrough,
    // matching macOS; visually mark it checked when the trigger is already Disabled.
    public bool ShowClearEditingAction =>
        !IsNativeKeyboardLocked &&
        !IsDirectPassthroughLockActive &&
        EditingTrigger.HasValue;

    public bool CanClearEditingAction =>
        ShowClearEditingAction &&
        !IsEditingDisabled;

    public string ClearEditingActionLabel => AppLocalization.Get("Mapping_ClearAction");

    public string ClearEditingActionToolTip => AppLocalization.Get("Mapping_ClearActionTip");

    public bool IsEditingSingleClick
    {
        get => EditingTrigger == ButtonTrigger.SingleClick;
        set { if (value) SwitchEditingTrigger(ButtonTrigger.SingleClick); }
    }
    public bool IsEditingDoubleClick
    {
        get => EditingTrigger == ButtonTrigger.DoubleClick;
        set { if (value) SwitchEditingTrigger(ButtonTrigger.DoubleClick); }
    }
    public bool IsEditingLongPress
    {
        get => EditingTrigger == ButtonTrigger.LongPress;
        set { if (value) SwitchEditingTrigger(ButtonTrigger.LongPress); }
    }

    public string EditingButtonDisplayName => EditingButton is { } b ? MappingItemViewModel.GetButtonDisplayName(b) : string.Empty;
    public string EditingTriggerDisplayName => EditingTrigger switch
    {
        ButtonTrigger.SingleClick => AppLocalization.Get("Trigger_Single"),
        ButtonTrigger.DoubleClick => AppLocalization.Get("Trigger_Double"),
        ButtonTrigger.LongPress => AppLocalization.Get("Trigger_Long"),
        _ => string.Empty
    };

    public ConfiguredButtonAction EditingConfiguredAction =>
        GetEditingGesture()?.Configured ?? ConfiguredButtonAction.Disabled;

    public bool IsEditingDisabled =>
        !IsNativeKeyboardLocked &&
        !IsDirectPassthroughLockActive &&
        (EditingConfiguredAction.Action == ButtonAction.Disabled ||
         (EditingTrigger is { } trig && trig != ButtonTrigger.SingleClick &&
          EditingConfiguredAction.Action == ButtonAction.DirectPassthrough));

    public bool IsDirectPassthroughLockActive =>
        !IsNativeKeyboardLocked &&
        EditingButton is { } btn &&
        EditingTrigger is { } trig &&
        trig != ButtonTrigger.SingleClick &&
        GetConfiguredAction(btn, ButtonTrigger.SingleClick).Action == ButtonAction.DirectPassthrough;

    public bool ShowLongPressHoldRepeatOption =>
        EditingTrigger == ButtonTrigger.LongPress && !IsDirectPassthroughLockActive && !IsNativeKeyboardLocked;

    public bool IsHoldRepeatSelected => EditingConfiguredAction.Action == ButtonAction.RepeatSingleClick;

    public bool ShowRepeatNeedsClickWarning =>
        IsHoldRepeatSelected &&
        EditingButton is { } btn &&
        !ButtonActionCatalog.CanRepeatOnHold(GetConfiguredAction(btn, ButtonTrigger.SingleClick));

    public bool ShowCategoryGrid => !IsDirectPassthroughLockActive && !IsNativeKeyboardLocked;
    public int ActionGridColumns => SelectedCategory == ButtonActionCategory.DirectPassthrough ? 1 : 3;
    public bool ShowDirectPassthroughHelp => !IsDirectPassthroughLockActive && !IsNativeKeyboardLocked && SelectedCategory == ButtonActionCategory.DirectPassthrough;
    private ConfiguredButtonAction? EditingSingleClick => EditingButton is { } button
        ? GetConfiguredAction(button, ButtonTrigger.SingleClick) : null;
    public string DirectPassthroughHelpText => ButtonActionCatalog.GetDirectPassthroughHelpText(EditingButton, SelectedDevice?.ModelType, EditingSingleClick);
    public string DirectPassthroughActiveNote => ButtonActionCatalog.GetDirectPassthroughActiveNote(EditingButton, SelectedDevice?.ModelType, EditingSingleClick);
    public bool ShowDirectPassthroughKeyEditor => ShowDirectPassthroughHelp &&
        EditingTrigger == ButtonTrigger.SingleClick && EditingConfiguredAction.Action == ButtonAction.DirectPassthrough &&
        EditingButton is { } btn && ButtonActionCatalog.SupportsDirectPassthrough(btn, SelectedDevice?.ModelType);

    public IReadOnlyList<PassthroughKeyOption> PassthroughKeyOptions
    {
        get
        {
            var button = EditingButton ?? RemoteButton.Ok;
            string language = AppLocalization.EffectiveLanguage;
            if (_passthroughKeyOptionsCache is not null &&
                _passthroughKeyOptionsButton == EditingButton &&
                _passthroughKeyOptionsLanguage == language)
                return _passthroughKeyOptionsCache;

            string defaultLabel = AppLocalization.Format("Mapping_PassthroughUsageDefault",
                ButtonActionCatalog.PassthroughKeyLabel(ButtonActionCatalog.GetDirectPassthroughKeyUsage(button)));
            byte[] usages = [0x2C, 0x28, 0x29, 0x2A, 0x2B, 0x52, 0x51, 0x50, 0x4F, 0x4B, 0x4E];
            _passthroughKeyOptionsCache =
            [
                new PassthroughKeyOption(0, defaultLabel),
                .. usages.Select(usage => new PassthroughKeyOption(usage,
                    $"{ButtonActionCatalog.PassthroughKeyLabel(usage)} (0x{usage:X2})"))
            ];
            _passthroughKeyOptionsButton = EditingButton;
            _passthroughKeyOptionsLanguage = language;
            return _passthroughKeyOptionsCache;
        }
    }

    public byte SelectedPassthroughKeyUsage
    {
        get => GetEditingGesture()?.Configured.PassthroughUsage ?? 0;
        set
        {
            if (_updatingPassthroughKeyUsage || !ShowDirectPassthroughKeyEditor ||
                EditingButton is not { } button || GetEditingGesture() is not { } gesture) return;
            var updated = gesture.Configured.Clone();
            if (updated.PassthroughUsage == value) return;
            _updatingPassthroughKeyUsage = true;
            try
            {
                updated.PassthroughUsage = value;
                updated.Normalize();
                gesture.SetConfigured(updated);
                var option = VisibleActionOptions.FirstOrDefault(o => o.Action == ButtonAction.DirectPassthrough);
                if (option != null)
                    option.ShortcutBadge = ButtonActionCatalog.GetDirectPassthroughBadgeLabel(button, SelectedDevice?.ModelType, updated);
                OnPropertyChanged(nameof(DirectPassthroughHelpText));
                OnPropertyChanged(nameof(DirectPassthroughActiveNote));
                OnPropertyChanged(nameof(SelectedPassthroughKeyUsage));
            }
            finally
            {
                _updatingPassthroughKeyUsage = false;
            }
        }
    }
    public bool ShowGenericActionGrid => ShowCategoryGrid && (Searching || SelectedCategory is not (ButtonActionCategory.CommonPhrases or ButtonActionCategory.Links));
    public bool ShowPhraseActionRow => ShowCategoryGrid && !Searching && SelectedCategory == ButtonActionCategory.CommonPhrases;
    public bool ShowCustomShortcutEditor =>
        !IsDirectPassthroughLockActive &&
        !IsNativeKeyboardLocked &&
        SelectedCategory == ButtonActionCategory.Custom &&
        EditingConfiguredAction.Action == ButtonAction.CustomShortcut;
    public bool ShowCustomShortcutSequenceEditor =>
        !IsDirectPassthroughLockActive &&
        !IsNativeKeyboardLocked &&
        SelectedCategory == ButtonActionCategory.Custom &&
        EditingConfiguredAction.Action == ButtonAction.CustomShortcutSequence;
    public bool ShowOpenUrlEditor => !IsDirectPassthroughLockActive && !IsNativeKeyboardLocked && SelectedCategory == ButtonActionCategory.Links && EditingConfiguredAction.Action == ButtonAction.OpenUrl;
    public bool ShowTextSnippetEditor => !IsDirectPassthroughLockActive && !IsNativeKeyboardLocked && SelectedCategory == ButtonActionCategory.CommonPhrases && EditingConfiguredAction.Action == ButtonAction.TextSnippet;
    public bool ShowCustomApplicationEditor => !IsDirectPassthroughLockActive && !IsNativeKeyboardLocked && SelectedCategory == ButtonActionCategory.Applications && EditingConfiguredAction.Action == ButtonAction.OpenCustomApplication;

    public string CustomShortcutDisplay =>
        string.IsNullOrWhiteSpace(EditingConfiguredAction.Shortcut)
            ? AppLocalization.Get("Mapping_CustomShortcut_None")
            : EditingConfiguredAction.Shortcut!;

    public bool HasCustomShortcutValue => !string.IsNullOrWhiteSpace(EditingConfiguredAction.Shortcut);

    public bool HasSequenceFirstShortcut => !string.IsNullOrWhiteSpace(EditingConfiguredAction.Shortcut);
    public string SequenceFirstShortcutDisplay =>
        HasSequenceFirstShortcut
            ? EditingConfiguredAction.Shortcut!.Trim()
            : AppLocalization.Get("Mapping_CustomShortcut_None");

    public bool HasSequenceSecondShortcut => !string.IsNullOrWhiteSpace(EditingConfiguredAction.SecondaryShortcut);
    public string SequenceSecondShortcutDisplay =>
        HasSequenceSecondShortcut
            ? EditingConfiguredAction.SecondaryShortcut!.Trim()
            : AppLocalization.Get("Mapping_CustomShortcut_None");

    public bool ShowSequenceIncompleteHint =>
        ShowCustomShortcutSequenceEditor && (!HasSequenceFirstShortcut || !HasSequenceSecondShortcut);

    public int SequenceEffectiveDelayMs => EditingConfiguredAction.EffectiveSecondaryShortcutDelayMs;

    public bool IsSequenceDelayHighlighted => IsSequenceDelayExpanded || SequenceEffectiveDelayMs > 0;

    public string SequenceDelaySummaryText =>
        SequenceEffectiveDelayMs == 0
            ? AppLocalization.Get("Mapping_ShortcutSequence_DelayNone")
            : AppLocalization.Format("Mapping_ShortcutSequence_DelayLabel", SequenceEffectiveDelayMs);

    public bool CanApplySequenceCustomDelay => TryParseValidSequenceCustomDelay(out _);

    public bool IsSequenceCustomDelayInvalid =>
        !string.IsNullOrWhiteSpace(SequenceCustomDelayInput) && !CanApplySequenceCustomDelay;

    private bool TryParseValidSequenceCustomDelay(out int value)
    {
        value = 0;
        string trimmed = SequenceCustomDelayInput?.Trim() ?? string.Empty;
        if (trimmed.Length == 0) return false;
        if (!int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)) return false;
        if (parsed < ShortcutSequenceDelayPolicy.MinimumDelayMs || parsed > ShortcutSequenceDelayPolicy.MaximumDelayMs)
            return false;
        value = parsed;
        return true;
    }

    public bool HasUrlInput => !string.IsNullOrWhiteSpace(UrlInput);
    public bool IsUrlValid => CustomActionUrlPolicy.TryValidateUrl(UrlInput, out _);
    public bool ShowInvalidUrlHint => HasUrlInput && !IsUrlValid;

    private IEnumerable<CustomApplicationProfile> EditorApplications
    {
        get
        {
            var pending = _edit?.PendingApplication;
            foreach (var app in _config.Current.CustomApplications)
                if (app.Id != pending?.Id) yield return app;
            if (pending != null) yield return pending;
        }
    }

    public CustomApplicationProfile? SelectedCustomApplication =>
        EditingConfiguredAction.ApplicationProfileId is { } id
            ? EditorApplications.FirstOrDefault(a => a.Id == id)
            : null;

    public bool HasSelectedCustomApplication => SelectedCustomApplication != null;
    public bool CanEditCustomApplicationArguments => SelectedCustomApplication is { ApplicationUserModelId: null };
    public bool HasCustomApplicationArgumentsInput => !string.IsNullOrWhiteSpace(CustomApplicationArgumentsInput);

    public string TriggerTimingHint => EditingTrigger switch
    {
        ButtonTrigger.DoubleClick when EditingConfiguredAction.Action is not (ButtonAction.Disabled or ButtonAction.DirectPassthrough) =>
            AppLocalization.Get("Mapping_Timing_Double"),
        ButtonTrigger.LongPress when EditingConfiguredAction.Action is not (ButtonAction.Disabled or ButtonAction.DirectPassthrough or ButtonAction.RepeatSingleClick) =>
            AppLocalization.Get("Mapping_Timing_Long"),
        ButtonTrigger.SingleClick => AppLocalization.Get("Mapping_Timing_Single"),
        _ => string.Empty
    };

    public bool IsTriggerTimingWarning =>
        (EditingTrigger == ButtonTrigger.DoubleClick && EditingConfiguredAction.Action is not (ButtonAction.Disabled or ButtonAction.DirectPassthrough)) ||
        (EditingTrigger == ButtonTrigger.LongPress && EditingConfiguredAction.Action is not (ButtonAction.Disabled or ButtonAction.DirectPassthrough or ButtonAction.RepeatSingleClick));

    public bool HasTriggerTimingHint => !string.IsNullOrEmpty(TriggerTimingHint);

    public bool IsG9N9N => SelectedDevice?.ModelType is RemoteModelType.GoogleG9N9N or RemoteModelType.GoogleGY3LE or RemoteModelType.GoogleZTKAIR57;
    public bool IsG9N9NLayout => SelectedDevice?.ModelType is RemoteModelType.GoogleG9N9N or RemoteModelType.GoogleZTKAIR57;
    public bool IsGY3LELayout => SelectedDevice?.ModelType == RemoteModelType.GoogleGY3LE;
    public bool IsT1 => SelectedDevice?.ModelType == RemoteModelType.T1Remote;
    public bool IsXiaomi => SelectedDevice?.IsXiaomi == true;

    public string DeviceNote => SelectedDevice == null
        ? AppLocalization.Get("Mapping_DeviceNote_Empty")
        : SelectedDevice.Definition.GetMappingDeviceNote();

    public string MappingNotice => SelectedDevice?.Definition.GetMappingNotice() ?? string.Empty;
    public bool HasMappingNotice => !string.IsNullOrEmpty(MappingNotice);

    public string ButtonMappingFaqUrl => AppLinks.ButtonMappingFaqUrl;
    internal ConfigService Config => _config;
    public bool CanOpenBackup => SelectedDevice is { ModelType: not RemoteModelType.Unknown };

    public void ReloadAfterBackupImport()
    {
        bool wasWheelEditing = IsShortcutWheelEditing;
        CloseEditor();
        _drafts.Clear();
        RefreshApplicationScopes();
        LoadMappings();
        if (wasWheelEditing) OpenShortcutWheelEditorCore();
        MappingRevision++;
        OnPropertyChanged(nameof(MappingRevision));
        MappingsChanged?.Invoke();
        CanvasStateChanged?.Invoke();
    }

    internal void RefreshLocalization()
    {
        RefreshApplicationScopes(SelectedApplicationScope?.Profile);
        RefreshAvailableApplicationPlaceholder();
        OnPropertyChanged(nameof(CategoryColumnWidth));
        foreach (var item in CurrentMappings)
            item.RefreshLocalization();
        RefreshEditorCollections();
        RefreshPassthroughKeyOptions();
        NotifyEditorProperties();
        OnPropertyChanged(nameof(DeviceNote));
        OnPropertyChanged(nameof(MappingNotice));
        OnPropertyChanged(nameof(HasMappingNotice));
        OnPropertyChanged(nameof(EditingButtonDisplayName));
        OnPropertyChanged(nameof(EditingTriggerDisplayName));
        OnPropertyChanged(nameof(RestoreEditingActionLabel));
        OnPropertyChanged(nameof(ClearEditingActionLabel));
        OnPropertyChanged(nameof(ClearEditingActionToolTip));
        OnPropertyChanged(nameof(ButtonMappingFaqUrl));
        OnPropertyChanged(nameof(ShortcutWheelModeTitle));
        OnPropertyChanged(nameof(ShortcutWheelScopeLabel));
        OnPropertyChanged(nameof(ShortcutWheelSelectedRemoteText));
        OnPropertyChanged(nameof(WheelLabels));
        CanvasStateChanged?.Invoke();
    }

    public MappingViewModel(ConfigService config) : this(config, null, null, null)
    {
    }

    public MappingViewModel(
        ConfigService config,
        Action<WizardMode>? openWizard,
        Action<string>? navigate = null,
        Func<bool>? isAdministrator = null)
    {
        _config = config;
        _openWizard = openWizard;
        _navigate = navigate;
        _isAdministrator = isAdministrator ?? RemoteBuddy.Platform.Windows.Bluetooth.BluetoothAdapterHelper.IsAdministrator;
        SyncDevicesCollection();
        _selectedDevice = Devices.FirstOrDefault(d => d.Id == _config.Current.SelectedDeviceId);
        // Application enumeration is deferred until the mapping page is first
        // shown (EnsureApplicationsLoaded). Doing it here would block startup:
        // PackageManager + manifest XML + registry + Process.GetProcesses().
        RefreshApplicationScopes();
        LoadMappings();
        OnPropertyChanged(nameof(DeviceNote));
        OnPropertyChanged(nameof(MappingNotice));
        OnPropertyChanged(nameof(HasMappingNotice));
        OnPropertyChanged(nameof(IsG9N9N));
        OnPropertyChanged(nameof(IsG9N9NLayout));
        OnPropertyChanged(nameof(IsGY3LELayout));
        OnPropertyChanged(nameof(IsT1));
        OnPropertyChanged(nameof(IsXiaomi));
    }

    internal void SetInstalledApplicationsForTest(IReadOnlySet<PresetApplication>? installedApps)
    {
        _installedAppsOverride = installedApps;
        RefreshEditorCollections();
    }

    internal void SetCustomApplicationInstalledResolverForTest(Func<CustomApplicationProfile, bool>? resolver)
    {
        _isCustomApplicationInstalledOverride = resolver;
        RefreshEditorCollections();
    }

    private bool IsCustomApplicationInstalled(CustomApplicationProfile profile)
    {
        if (_isCustomApplicationInstalledOverride != null)
        {
            return _isCustomApplicationInstalledOverride(profile);
        }

        if (!string.IsNullOrWhiteSpace(profile.ApplicationUserModelId))
        {
            return WindowsApplicationLauncher.IsValidPackagedApplicationId(profile.ApplicationUserModelId);
        }

        return !string.IsNullOrWhiteSpace(profile.ExecutablePath) && File.Exists(profile.ExecutablePath);
    }

    private bool _isSyncingDevices;
    private bool _isSyncingSubEditorInputs;

    [RelayCommand]
    public void AddDevice() => _openWizard?.Invoke(WizardMode.DeviceOnly);

    [RelayCommand]
    public void OpenCommonPhrases() => _navigate?.Invoke("CommonPhrases");

    [RelayCommand]
    public void OpenShortcutWheelEditor()
    {
        if (IsShortcutWheelEditing) return;
        if (SelectedDevice == null || !HasDevices || !MayLeaveForm()) return;
        OpenShortcutWheelEditorCore();
    }

    private void OpenShortcutWheelEditorCore()
    {
        if (SelectedDevice is not { } device) return;
        if (!MayLeaveForm()) return;
        var slots = ShortcutWheel.Buttons(device.ModelType);
        if (slots.Count == 0) return;

        ResetBrowser();
        EditingButton = null;
        EditingTrigger = null;
        EditingWheelButton = null;
        InvalidateWheelGesture();
        // The shortcut wheel is global to the remote; leave any application scope first.
        if (IsApplicationMapping && ApplicationScopes.Count > 0)
        {
            SelectedApplicationScope = ApplicationScopes[0];
        }
        IsShortcutWheelEditing = true;
        EditingWheelButton = slots[0];
        BeginEdit(slots[0], ButtonTrigger.SingleClick);
    }

    public void OpenShortcutWheelSlot(RemoteButton button)
    {
        if (!IsShortcutWheelEditing || EditingButton == button) return;
        if (SelectedDevice is not { } device || !ShortcutWheel.Buttons(device.ModelType).Contains(button)) return;
        if (!MayLeaveForm()) return;
        BeginEdit(button, ButtonTrigger.SingleClick);
    }

    [RelayCommand]
    public void OpenVoiceIntegration() => _navigate?.Invoke("Integrations");

    internal Action<string> OpenUrlAction { get; set; } = AppLinks.OpenExternalUrl;

    [RelayCommand]
    public void OpenFaq() => OpenUrlAction(AppLinks.ButtonMappingFaqUrl);

    partial void OnSelectedDeviceChanged(RemoteDevice? value)
    {
        OnPropertyChanged(nameof(DetailDevice));
        OnPropertyChanged(nameof(CanOpenBackup));
        var key = EditingButton;
        var trigger = EditingTrigger;
        var wasWheelEditing = IsShortcutWheelEditing;
        var previousScope = ActiveApplicationProfile;
        CloseEditor();
        var matchingScope = key != null && previousScope != null
            ? value?.ApplicationButtonProfiles.FirstOrDefault(profile =>
                string.Equals(profile.ExecutablePath, previousScope.ExecutablePath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(profile.PackageFamilyName, previousScope.PackageFamilyName, StringComparison.OrdinalIgnoreCase))
            : null;
        RefreshApplicationScopes(matchingScope);
        OnPropertyChanged(nameof(DeviceNote));
        OnPropertyChanged(nameof(MappingNotice));
        OnPropertyChanged(nameof(HasMappingNotice));
        OnPropertyChanged(nameof(IsG9N9N));
        OnPropertyChanged(nameof(IsG9N9NLayout));
        OnPropertyChanged(nameof(IsGY3LELayout));
        OnPropertyChanged(nameof(IsT1));
        OnPropertyChanged(nameof(IsXiaomi));
        if (!_isSyncingDevices)
        {
            LoadMappings();
            if (wasWheelEditing)
            {
                RefreshApplicationScopes();
                OpenShortcutWheelEditorCore();
            }
            else if (key is { } button && trigger is { } gesture && CurrentMappings.Any(m => m.Button == button))
            {
                BeginEdit(button, gesture);
            }
        }
    }

    partial void OnCustomShortcutInputChanged(string value)
    {
        if (_isSyncingSubEditorInputs || (EditingConfiguredAction.Action != ButtonAction.CustomShortcut)) return;
        string trimmed = value?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(trimmed) && !NativeInputSender.TryParseShortcut(trimmed, out _, out _))
        {
            ShortcutValidationError = AppLocalization.Format("Mapping_ShortcutUnrecognizedFull", trimmed);
            return;
        }
        ShortcutValidationError = string.Empty;
        if (GetEditingGesture() is { } gesture)
        {
            var next = gesture.Configured.Clone();
            next.Shortcut = string.IsNullOrEmpty(trimmed) ? null : trimmed;
            gesture.SetConfigured(next);
            NotifyEditorProperties();
        }
    }

    partial void OnUrlInputChanged(string value)
    {
        if (_isSyncingSubEditorInputs) return;
        UrlTestFeedback = string.Empty;
        if (GetEditingGesture() is { } gesture && gesture.Action == ButtonAction.OpenUrl)
        {
            var next = gesture.Configured.Clone();
            next.Url = CustomActionUrlPolicy.NormalizedInput(value);
            gesture.SetConfigured(next);
        }
        OnPropertyChanged(nameof(HasUrlInput));
        OnPropertyChanged(nameof(IsUrlValid));
        OnPropertyChanged(nameof(ShowInvalidUrlHint));
    }

    partial void OnSnippetInputChanged(string value)
    {
        if (_isSyncingSubEditorInputs) return;
        if (GetEditingGesture() is { } gesture && gesture.Action == ButtonAction.TextSnippet)
        {
            var next = gesture.Configured.Clone();
            next.Text = string.IsNullOrEmpty(value) ? null : value;
            gesture.SetConfigured(next);
        }
    }

    partial void OnCustomApplicationArgumentsInputChanged(string value)
    {
        if (_isSyncingSubEditorInputs) return;
        if (GetEditingGesture() is { } gesture && gesture.Action == ButtonAction.OpenCustomApplication)
        {
            var next = gesture.Configured.Clone();
            next.Arguments = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            gesture.SetConfigured(next);
        }
    }

    [RelayCommand]
    public void SelectButton(string buttonName)
    {
        if (Enum.TryParse<RemoteButton>(buttonName, out var btn))
        {
            var match = CurrentMappings.FirstOrDefault(m => m.Button == btn);
            if (match != null)
            {
                SelectedMapping = match;
                CanvasStateChanged?.Invoke();
            }
        }
    }

    public void SelectButton(RemoteButton button)
    {
        var match = CurrentMappings.FirstOrDefault(m => m.Button == button);
        if (match != null)
        {
            SelectedMapping = match;
            CanvasStateChanged?.Invoke();
        }
    }

    public void BeginEdit(RemoteButton button, ButtonTrigger trigger)
    {
        if (!MayLeaveForm()) return;
        if (IsShortcutWheelEditing)
        {
            if (SelectedDevice is not { } wheelDevice || !ShortcutWheel.Buttons(wheelDevice.ModelType).Contains(button))
            {
                CloseEditor();
                return;
            }
            ResetBrowser();
            InvalidateWheelGesture();
            EditingButton = button;
            EditingTrigger = ButtonTrigger.SingleClick;
            EditingWheelButton = button;
            RefreshPassthroughKeyOptions();

            var wheelConfigured = GetConfiguredAction(button, ButtonTrigger.SingleClick);
            var wheelVisibleFilters = GetVisibleCategoriesForEdit(button, ButtonTrigger.SingleClick);
            var wheelCategory = ButtonActionCatalog.GetCategory(wheelConfigured.Action);
            SelectedCategory = wheelConfigured.Action == ButtonAction.Disabled || !wheelVisibleFilters.Contains(wheelCategory)
                ? ButtonActionCategory.BasicKeys
                : wheelCategory;

            StartForm(wheelConfigured.Action);
            SyncSubEditorInputs(wheelConfigured);
            RefreshEditorCollections();
            NotifyEditorProperties();
            return;
        }

        ResetBrowser();
        if (trigger != ButtonTrigger.SingleClick &&
            (IsSingleClickOnlyButton(button) || IsGestureLockedByDirectPassthrough(button, trigger)))
            trigger = ButtonTrigger.SingleClick;

        SelectButton(button);
        EditingButton = button;
        EditingTrigger = trigger;
        RefreshPassthroughKeyOptions();

        var configured = GetConfiguredAction(button, trigger);
        var visibleFilters = GetVisibleCategoriesForEdit(button, trigger);
        var category = ButtonActionCatalog.GetCategory(configured.Action);
        if (configured.Action is ButtonAction.Disabled or ButtonAction.RepeatSingleClick)
        {
            SelectedCategory = ButtonActionCategory.BasicKeys;
        }
        else if (visibleFilters.Contains(category))
        {
            SelectedCategory = category;
        }
        else
        {
            SelectedCategory = ButtonActionCategory.BasicKeys;
        }

        StartForm(configured.Action);
        SyncSubEditorInputs(configured);
        RefreshEditorCollections();
        NotifyEditorProperties();
    }

    private IReadOnlyList<ButtonActionCategory> GetVisibleCategoriesForEdit(RemoteButton button, ButtonTrigger trigger)
    {
        var categories = ButtonActionCatalog.GetVisibleCategories(button, trigger, SelectedDevice?.ModelType);
        return IsShortcutWheelEditing
            ? categories.Where(category => category != ButtonActionCategory.DirectPassthrough).ToArray()
            : categories;
    }

    private void InvalidateWheelGesture()
    {
        _wheelGesture = null;
        _wheelGestureButton = null;
        _wheelGestureDeviceId = null;
    }

    private MappingGestureViewModel? GetWheelGesture(RemoteButton button)
    {
        if (SelectedDevice is not { } device) return null;
        if (_wheelGesture != null && _wheelGestureButton == button &&
            string.Equals(_wheelGestureDeviceId, device.Id, StringComparison.Ordinal))
        {
            return _wheelGesture;
        }

        var mapping = new ButtonMapping { Button = button };
        mapping.SetConfiguredAction(ButtonTrigger.SingleClick, device.GetWheelAction(button));
        MappingGestureViewModel? gesture = null;
        gesture = new MappingGestureViewModel(mapping, ButtonTrigger.SingleClick,
            () => OnWheelGestureModified(button, gesture!));
        _wheelGesture = gesture;
        _wheelGestureButton = button;
        _wheelGestureDeviceId = device.Id;
        return gesture;
    }

    private void OnWheelGestureModified(RemoteButton button, MappingGestureViewModel gesture)
    {
        if (!IsShortcutWheelEditing || SelectedDevice is not { } device) return;
        if (!ShortcutWheel.Buttons(device.ModelType).Contains(button)) return;
        var value = gesture.Configured.Clone();
        value.Normalize();
        if (!ShortcutWheel.Allows(value.Action)) return;
        _config.Update(cfg =>
        {
            var target = cfg.Devices.FirstOrDefault(d =>
                string.Equals(d.Id, device.Id, StringComparison.OrdinalIgnoreCase));
            target?.SetWheelAction(button, value);
        });
        MappingRevision++;
        OnPropertyChanged(nameof(MappingRevision));
        OnPropertyChanged(nameof(WheelLabels));
        OnPropertyChanged(nameof(WheelButtons));
        MappingsChanged?.Invoke();
        CanvasStateChanged?.Invoke();
        NotifyEditorProperties();
    }

    [RelayCommand]
    public void SwitchEditingTrigger(ButtonTrigger trigger)
    {
        if (EditingButton is not { } btn || EditingTrigger == trigger) return;
        if (!CanEditGesture(btn, trigger)) return;
        BeginEdit(btn, trigger);
    }

    [RelayCommand]
    public void CloseEditor()
    {
        ResetBrowser();
        EditingButton = null;
        EditingTrigger = null;
        IsShortcutWheelEditing = false;
        EditingWheelButton = null;
        InvalidateWheelGesture();
        ShortcutValidationError = string.Empty;
        UrlTestFeedback = string.Empty;
        NotifyEditorProperties();
        CanvasStateChanged?.Invoke();
    }

    [RelayCommand]
    public void SelectCategory(ButtonActionCategory category)
    {
        if (category != SelectedCategory || _edit == null)
        {
            if (!MayLeaveForm()) return;
            _edit = null;
            SelectedCategory = category;
            var action = EditingConfiguredAction.Action;
            if (category == ButtonActionCategory.Links) StartForm(ButtonAction.OpenUrl);
            else if (ButtonActionCatalog.GetCategory(action) == category) StartForm(action);
            SyncSubEditorInputs(EditingConfiguredAction);
        }
        ActionSearch = string.Empty;
        RefreshEditorCollections();
        NotifyEditorProperties();
    }

    [RelayCommand]
    public void SelectAction(ButtonAction action)
    {
        if (IsNativeKeyboardLocked || IsDirectPassthroughLockActive || GetSavedGesture() is not { } gesture) return;
        if (IsShortcutWheelEditing && !ShortcutWheel.Allows(action)) return;
        if (_edit?.Field.Action == action)
        {
            ActionSearch = string.Empty;
            return;
        }
        if (!MayLeaveForm()) return;
        ActionSearch = string.Empty;
        SelectedCategory = ButtonActionCatalog.GetCategory(action);
        if (HasParameters(action))
            StartForm(action);
        else
        {
            ResetBrowser();
            // A default may still be in memory only. Selecting it explicitly must persist it
            // without resetting a previously chosen passthrough key.
            gesture.SetConfigured(gesture.Action == action
                ? gesture.Configured : new ConfiguredButtonAction { Action = action });
        }
        SyncSubEditorInputs(EditingConfiguredAction);
        RefreshEditorCollections();
        NotifyEditorProperties();
    }

    [RelayCommand]
    public void SelectHoldRepeat()
    {
        if (!CanUseRepeat) return;
        SelectAction(ButtonAction.RepeatSingleClick);
    }

    [RelayCommand]
    public void RestoreDefaultAction()
    {
        if (!CanRestoreEditingDefault || EditingButton is not { } btn || EditingTrigger is not { } trig || SelectedDevice == null) return;
        if (GetSavedGesture() is not { } gesture || !MayLeaveForm()) return;

        ResetBrowser();
        var def = FallbackAction(SelectedDevice, btn, trig);
        gesture.SetConfigured(def);
        var visibleFilters = GetVisibleCategoriesForEdit(btn, trig);
        var targetCat = ButtonActionCatalog.GetCategory(def.Action);
        SelectedCategory = def.Action is ButtonAction.Disabled or ButtonAction.RepeatSingleClick
            ? ButtonActionCategory.BasicKeys
            : (visibleFilters.Contains(targetCat) ? targetCat : ButtonActionCategory.BasicKeys);

        StartForm(def.Action);
        SyncSubEditorInputs(def);
        RefreshEditorCollections();
        NotifyEditorProperties();
    }

    [RelayCommand]
    public void ClearEditingAction()
    {
        if (IsNativeKeyboardLocked || IsDirectPassthroughLockActive ||
            !EditingTrigger.HasValue ||
            GetSavedGesture() is not { } gesture || !MayLeaveForm()) return;
        ResetBrowser();
        if (!gesture.Configured.Equals(ConfiguredButtonAction.Disabled)) gesture.Clear();
        SyncSubEditorInputs(ConfiguredButtonAction.Disabled);
        RefreshEditorCollections();
        NotifyEditorProperties();
    }

    [RelayCommand]
    public void OpenShortcutPicker()
    {
        if (IsNativeKeyboardLocked || IsDirectPassthroughLockActive) return;
        var current = EditingConfiguredAction;
        if (ShowCustomShortcutEditor)
            RequestOpenShortcutPicker?.Invoke(ButtonAction.CustomShortcut, current.Shortcut, false);
    }

    [RelayCommand]
    public void OpenSequenceFirstShortcutPicker()
    {
        if (IsNativeKeyboardLocked || IsDirectPassthroughLockActive) return;
        RequestOpenShortcutPicker?.Invoke(ButtonAction.CustomShortcutSequence, EditingConfiguredAction.Shortcut, false);
    }

    [RelayCommand]
    public void OpenSequenceSecondShortcutPicker()
    {
        if (IsNativeKeyboardLocked || IsDirectPassthroughLockActive) return;
        RequestOpenShortcutPicker?.Invoke(ButtonAction.CustomShortcutSequence, EditingConfiguredAction.SecondaryShortcut, true);
    }

    [RelayCommand]
    public void ClearSequenceFirstShortcut()
    {
        ApplyCustomShortcut(null, ButtonAction.CustomShortcutSequence, secondaryStep: false);
    }

    [RelayCommand]
    public void ClearSequenceSecondShortcut()
    {
        ApplyCustomShortcut(null, ButtonAction.CustomShortcutSequence, secondaryStep: true);
    }

    [RelayCommand]
    public void ToggleSequenceDelayEditor()
    {
        if (IsSequenceDelayExpanded)
        {
            if (!CanApplySequenceCustomDelay) return;
            ApplySequenceCustomDelay();
        }
        IsSequenceDelayExpanded = !IsSequenceDelayExpanded;
    }

    [RelayCommand]
    public void SelectSequenceDelayPreset(int delayMs) => SetSequenceDelayMs(delayMs);

    [RelayCommand]
    public void ApplySequenceCustomDelay()
    {
        if (TryParseValidSequenceCustomDelay(out int parsed))
        {
            SetSequenceDelayMs(parsed);
        }
    }

    public void SetSequenceDelayMs(int delayMs)
    {
        if (IsNativeKeyboardLocked || IsDirectPassthroughLockActive || GetEditingGesture() is not { } gesture) return;
        int clamped = ShortcutSequenceDelayPolicy.Clamped(delayMs);
        var next = gesture.Action == ButtonAction.CustomShortcutSequence
            ? gesture.Configured.Clone()
            : new ConfiguredButtonAction { Action = ButtonAction.CustomShortcutSequence };
        next.Action = ButtonAction.CustomShortcutSequence;
        next.SecondaryShortcutDelayMs = ShortcutSequenceDelayPolicy.StoredValue(clamped, ButtonAction.CustomShortcutSequence);
        gesture.SetConfigured(next);
        SequenceCustomDelayInput = clamped.ToString(CultureInfo.InvariantCulture);
        RefreshSequenceDelayPresets();
        NotifyEditorProperties();
    }

    public void ApplyCustomShortcut(
        string? shortcut,
        ButtonAction? action = null,
        bool secondaryStep = false)
    {
        if (IsNativeKeyboardLocked || IsDirectPassthroughLockActive || GetEditingGesture() is not { } gesture) return;
        var targetAction = action ?? (ButtonActionCatalog.UsesShortcut(gesture.Action)
            ? gesture.Action : ButtonAction.CustomShortcut);
        if (!ButtonActionCatalog.UsesShortcut(targetAction)) return;
        string? normalized = string.IsNullOrWhiteSpace(shortcut) ? null : shortcut.Trim();
        if (normalized != null && !NativeInputSender.TryParseShortcut(normalized, out _, out _))
        {
            ShortcutValidationError = AppLocalization.Format("Mapping_ShortcutUnrecognized", normalized);
            return;
        }
        ShortcutValidationError = string.Empty;
        SelectedCategory = ButtonActionCategory.Custom;

        if (targetAction == ButtonAction.CustomShortcutSequence)
        {
            var nextSequence = gesture.Action == ButtonAction.CustomShortcutSequence
                ? gesture.Configured.Clone()
                : new ConfiguredButtonAction { Action = ButtonAction.CustomShortcutSequence };
            nextSequence.Action = ButtonAction.CustomShortcutSequence;
            if (secondaryStep)
            {
                nextSequence.SecondaryShortcut = normalized;
            }
            else
            {
                nextSequence.Shortcut = normalized;
            }
            gesture.SetConfigured(nextSequence);
            if (!IsSequenceDelayExpanded) SyncSubEditorInputs(nextSequence);
            RefreshEditorCollections();
            NotifyEditorProperties();
            return;
        }

        var next = new ConfiguredButtonAction
        {
            Action = targetAction,
            Shortcut = normalized
        };
        gesture.SetConfigured(next);
        SyncSubEditorInputs(next);
        RefreshEditorCollections();
        NotifyEditorProperties();
    }

    [RelayCommand]
    public void ClearCustomShortcut()
    {
        if (IsNativeKeyboardLocked || IsDirectPassthroughLockActive || GetEditingGesture() is not { } gesture) return;
        ShortcutValidationError = string.Empty;
        var next = gesture.Configured.Clone();
        next.Shortcut = null;
        gesture.SetConfigured(next);
        SyncSubEditorInputs(next);
        NotifyEditorProperties();
    }

    [RelayCommand]
    public void ApplySettingsUrlTemplate()
    {
        UrlInput = "ms-settings:bluetooth";
    }

    [RelayCommand]
    public void ClearUrl()
    {
        UrlInput = string.Empty;
        UrlTestFeedback = string.Empty;
    }

    [RelayCommand]
    public void TestOpenUrl()
    {
        string? failure = null;
        bool ok = WindowsApplicationLauncher.OpenUrl(UrlInput, reason => failure = reason);
        IsUrlTestSuccess = ok;
        UrlTestFeedback = ok
            ? AppLocalization.Get("Mapping_UrlTest_Opened")
            : failure ?? AppLocalization.Get("Mapping_UrlTest_Failed");
    }

    public void AddCustomApplication(string executablePath, string? applicationUserModelId = null, string? catalogName = null)
    {
        if (IsNativeKeyboardLocked || IsDirectPassthroughLockActive || string.IsNullOrWhiteSpace(executablePath)) return;
        if (_edit?.Field.Action != ButtonAction.OpenCustomApplication) SelectAction(ButtonAction.OpenCustomApplication);
        if (_edit is not { Field.Action: ButtonAction.OpenCustomApplication } edit) return;

        string path = executablePath.Trim();
        var existing = applicationUserModelId == null ? null : EditorApplications.FirstOrDefault(a =>
            string.Equals(a.ApplicationUserModelId, applicationUserModelId, StringComparison.OrdinalIgnoreCase));
        existing ??= EditorApplications.FirstOrDefault(a => a.ApplicationUserModelId == null &&
            string.Equals(a.ExecutablePath, path, StringComparison.OrdinalIgnoreCase));

        if (existing == null)
        {
            string name = catalogName ?? Path.GetFileNameWithoutExtension(path);
            edit.PendingApplication = new CustomApplicationProfile
            {
                DisplayName = string.IsNullOrWhiteSpace(name) ? path : name,
                ExecutablePath = path,
                ApplicationUserModelId = applicationUserModelId
            };
        }
        else if (existing.ApplicationUserModelId == null && applicationUserModelId != null)
        {
            // An MSIX identity upgrade also belongs to the draft, even if the ID stays the same.
            edit.PendingApplication = existing.Clone();
            edit.PendingApplication.ApplicationUserModelId = applicationUserModelId;
        }

        SelectCustomApplication(existing?.Id ?? edit.PendingApplication!.Id);
    }

    [RelayCommand]
    public void SelectCustomApplication(string profileId)
    {
        if (IsNativeKeyboardLocked || IsDirectPassthroughLockActive ||
            _edit is not { Field.Action: ButtonAction.OpenCustomApplication } edit) return;
        var targetProfile = EditorApplications.FirstOrDefault(app => app.Id == profileId);
        if (targetProfile == null) return;
        if (edit.PendingApplication?.Id != profileId) edit.PendingApplication = null;
        var gesture = edit.Field;
        var next = gesture.Configured.Clone();
        bool switchedProfile = !string.Equals(next.ApplicationProfileId, profileId, StringComparison.Ordinal);
        next.Action = ButtonAction.OpenCustomApplication;
        next.ApplicationProfileId = profileId;
        if (switchedProfile || targetProfile.ApplicationUserModelId != null)
        {
            next.Arguments = null;
        }
        gesture.SetConfigured(next);
        SyncSubEditorInputs(next);
        RefreshEditorCollections();
        NotifyEditorProperties();
    }

    [RelayCommand]
    public void ClearCustomApplicationArguments()
    {
        CustomApplicationArgumentsInput = string.Empty;
    }

    public int GetCustomApplicationReferenceCount(string profileId) =>
        _config.Current.CountCustomApplicationReferences(profileId);

    [RelayCommand]
    public void DeleteCustomApplication(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return;
        var editingButton = EditingButton;
        var editingWheelButton = IsShortcutWheelEditing ? EditingWheelButton : null;
        var edit = _edit;
        if (edit?.PendingApplication?.Id == profileId)
        {
            CancelForm();
            return;
        }
        _config.Update(cfg => cfg.RemoveCustomApplicationProfile(profileId));
        _drafts.Clear();
        LoadMappings();
        InvalidateWheelGesture();
        MappingsChanged?.Invoke();
        if (editingWheelButton is { } wheelButton)
        {
            if (edit != null)
            {
                var proposed = edit.Field.Configured;
                StartForm(edit.Field.Action);
                if (proposed.ApplicationProfileId != profileId && _edit is { } refreshed)
                {
                    refreshed.PendingApplication = edit.PendingApplication;
                    refreshed.Field.SetConfigured(proposed);
                }
            }
            else
            {
                ResetBrowser();
                BeginEdit(wheelButton, ButtonTrigger.SingleClick);
            }
        }
        else if (editingButton is { } btn)
        {
            SelectButton(btn);
            if (edit != null)
            {
                var proposed = edit.Field.Configured;
                StartForm(edit.Field.Action);
                if (proposed.ApplicationProfileId != profileId && _edit is { } refreshed)
                {
                    refreshed.PendingApplication = edit.PendingApplication;
                    refreshed.Field.SetConfigured(proposed);
                }
            }
        }
        MappingRevision++;
        OnPropertyChanged(nameof(MappingRevision));
        OnPropertyChanged(nameof(CanRestoreEditingDefault));
        if (IsEditorOpen)
        {
            SyncSubEditorInputs(EditingConfiguredAction);
        }
        RefreshEditorCollections();
        NotifyEditorProperties();
    }

    [RelayCommand]
    public void TestCustomApplication()
    {
        if (SelectedCustomApplication is { } profile)
        {
            WindowsApplicationLauncher.LaunchOrActivateCustom(profile, EditingConfiguredAction.Arguments);
        }
    }

    public ConfiguredButtonAction GetConfiguredAction(RemoteButton button, ButtonTrigger trigger)
    {
        if (IsShortcutWheelEditing && trigger == ButtonTrigger.SingleClick && SelectedDevice is { } wheelDevice)
            return wheelDevice.GetWheelAction(button);
        var item = CurrentMappings.FirstOrDefault(m => m.Button == button);
        return item?.GetGesture(trigger).Configured ?? ConfiguredButtonAction.Disabled;
    }

    public string GetActionSummary(RemoteButton button, ButtonTrigger trigger, bool detailed = false)
    {
        var configured = GetConfiguredAction(button, trigger);
        var single = GetConfiguredAction(button, ButtonTrigger.SingleClick);
        return ButtonActionCatalog.FormatActionSummary(
            button,
            trigger,
            configured,
            single,
            ResolveCustomApplicationName,
            detailed,
            SelectedDevice?.ModelType,
            _config.Current.VoiceInputModes);
    }

    private string? ResolveCustomApplicationName(string? profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId)) return null;
        return _config.Current.CustomApplications
            .FirstOrDefault(a => string.Equals(a.Id, profileId, StringComparison.Ordinal))
            ?.DisplayName;
    }

    internal void NotifyHardwarePress(RemoteButton button) => NotifyHardwareButtonState(button, isDown: true);

    internal void NotifyHardwareButtonState(RemoteButton button, bool isDown)
    {
        if (isDown)
        {
            _activeButtons.Add(button);
            SelectButton(button);
            HardwareButtonPressed?.Invoke(button);
        }
        else
        {
            _activeButtons.Remove(button);
        }
        CanvasStateChanged?.Invoke();
    }

    [RelayCommand]
    public void ClearSelectedMapping()
    {
        if (SelectedMapping != null)
        {
            SelectedMapping.Clear();
            SaveMappings();
            RefreshEditorCollections();
            NotifyEditorProperties();
        }
    }

    public void ResetToDefaults()
    {
        if (IsApplicationMapping) return;
        var selectedDev = SelectedDevice;
        if (selectedDev != null && _config.Current.Devices.Contains(selectedDev))
        {
            var defaults = RemoteDevice.CreateDefaultMappings(selectedDev.ModelType);
            _drafts.Remove(selectedDev.Id);
            _config.Update(cfg =>
            {
                if (cfg.Devices.Contains(selectedDev))
                {
                    selectedDev.Mappings = defaults;
                    selectedDev.WheelOverrides = null;
                }
            });
            MappingsChanged?.Invoke();
            EditingButton = null;
            EditingTrigger = null;
            IsShortcutWheelEditing = false;
            EditingWheelButton = null;
            InvalidateWheelGesture();
            LoadMappings();
            NotifyEditorProperties();
        }
    }

    public void SyncSelectedDeviceWithConfig()
    {
        SyncDevicesCollection();
        var targetId = _config.Current.SelectedDeviceId;
        if (!string.IsNullOrEmpty(targetId))
        {
            var match = Devices.FirstOrDefault(d => d.Id == targetId);
            if (match != null)
            {
                if (SelectedDevice == null || SelectedDevice.Id != match.Id)
                {
                    SelectedDevice = match;
                }
                else
                {
                    // The wizard may re-save the same device with a different set of
                    // application profiles; keep the scope dropdown in sync.
                    RefreshApplicationScopes();
                    LoadMappings();
                }
                return;
            }
        }
        else if (SelectedDevice == null && Devices.Count > 0)
        {
            SelectedDevice = Devices[0];
            return;
        }
    }

    public void SyncDeviceOrder() => SyncDevicesCollection();

    private void SyncDevicesCollection()
    {
        if (_isSyncingDevices) return;
        _isSyncingDevices = true;
        try
        {
            var desired = RemoteDeviceNamePolicy.PrioritizeConnected(
                ConfigService.DeduplicateDevices(_config.Current.Devices, _config.Current.SelectedDeviceId),
                d => d.IsConnected);
            var configuredIds = desired.Select(d => d.Id).ToHashSet();

            foreach (var staleId in _drafts.Keys.Where(id => !configuredIds.Contains(id)).ToArray())
            {
                _drafts.Remove(staleId);
            }

            for (int i = Devices.Count - 1; i >= 0; i--)
            {
                if (!desired.Contains(Devices[i]))
                {
                    Devices.RemoveAt(i);
                }
            }

            for (int targetIndex = 0; targetIndex < desired.Count; targetIndex++)
            {
                var item = desired[targetIndex];
                int currentIndex = Devices.IndexOf(item);
                if (currentIndex < 0)
                {
                    Devices.Insert(targetIndex, item);
                }
                else if (currentIndex != targetIndex)
                {
                    Devices.Move(currentIndex, targetIndex);
                }
            }

            OnPropertyChanged(nameof(HasDevices));
            OnPropertyChanged(nameof(ShowOverview));
        }
        finally
        {
            _isSyncingDevices = false;
        }
    }

    public void SyncWithDevices()
    {
        SyncDevicesCollection();
        if (SelectedDevice != null && !_config.Current.Devices.Contains(SelectedDevice))
        {
            var replacement = !string.IsNullOrEmpty(_config.Current.SelectedDeviceId)
                ? Devices.FirstOrDefault(d => d.Id == _config.Current.SelectedDeviceId)
                : null;
            SelectedDevice = replacement ?? Devices.FirstOrDefault();
            if (SelectedDevice == null)
            {
                LoadMappings();
            }
            return;
        }
        LoadMappings();
        OnPropertyChanged(nameof(DeviceNote));
        OnPropertyChanged(nameof(IsG9N9N));
        OnPropertyChanged(nameof(IsG9N9NLayout));
        OnPropertyChanged(nameof(IsGY3LELayout));
        OnPropertyChanged(nameof(IsT1));
        OnPropertyChanged(nameof(IsXiaomi));
    }

    public void LoadMappings()
    {
        SyncDevicesCollection();
        CurrentMappings.Clear();

        if (SelectedDevice != null && !_config.Current.Devices.Contains(SelectedDevice))
        {
            SelectedDevice = Devices.FirstOrDefault(d => d.Id == _config.Current.SelectedDeviceId)
                ?? Devices.FirstOrDefault();
            return;
        }

        if (SelectedDevice == null && Devices.Count > 0)
        {
            SelectedDevice = Devices.FirstOrDefault(d => d.Id == _config.Current.SelectedDeviceId)
                ?? Devices[0];
            return;
        }

        var selectedDev = SelectedDevice;
        if (selectedDev != null)
        {
            var profile = ActiveApplicationProfile;
            var ownerMappings = selectedDev.Mappings ?? [];
            var buttons = GetSupportedButtonsForModel(selectedDev.ModelType, ownerMappings);
            if (profile == null && _drafts.TryGetValue(selectedDev.Id, out var draft))
            {
                if (draft.Select(item => item.Button).SequenceEqual(buttons))
                {
                    foreach (var item in draft) CurrentMappings.Add(item);
                    SelectedMapping = CurrentMappings.FirstOrDefault(m => m.Button == RemoteButton.Ok)
                        ?? CurrentMappings.FirstOrDefault();
                    CanvasStateChanged?.Invoke();
                    return;
                }
                _drafts.Remove(selectedDev.Id);
            }

            if (selectedDev.Mappings == null || selectedDev.Mappings.Count == 0)
            {
                var defaults = RemoteDevice.CreateDefaultMappings(selectedDev.ModelType);
                _config.Update(cfg =>
                {
                    if (cfg.Devices.Contains(selectedDev))
                    {
                        selectedDev.Mappings = defaults;
                    }
                });
                ownerMappings = selectedDev.Mappings ?? [];
            }

            var owner = selectedDev;
            foreach (var button in buttons)
            {
                var mapping = ownerMappings.FirstOrDefault(m => m.Button == button)
                    ?? new ButtonMapping { Button = button };
                if (profile != null) mapping = profile.Resolve(mapping).Clone();
                mapping.MigrateLegacyIfNeeded();
                CurrentMappings.Add(new MappingItemViewModel(mapping, profile == null
                    ? () => OnMappingItemModified(owner)
                    : () => SaveApplicationMapping(owner, profile, mapping), owner.Id));
            }
            if (profile == null) _drafts[owner.Id] = CurrentMappings.ToList();
        }

        SelectedMapping = CurrentMappings.FirstOrDefault(m => m.Button == RemoteButton.Ok)
            ?? CurrentMappings.FirstOrDefault();
        CanvasStateChanged?.Invoke();
    }

    private static RemoteButton[] GetSupportedButtonsForModel(RemoteModelType modelType, IReadOnlyList<ButtonMapping> ownerMappings)
    {
        return modelType switch
        {
            RemoteModelType.XiaomiRC001 or RemoteModelType.XiaomiRC003 or RemoteModelType.Unknown =>
                [
                    RemoteButton.Power, RemoteButton.Up, RemoteButton.Left, RemoteButton.Ok, RemoteButton.Right, RemoteButton.Down,
                    RemoteButton.Back, RemoteButton.Home, RemoteButton.Menu, RemoteButton.VolumeUp, RemoteButton.VolumeDown, RemoteButton.LiveTv
                ],
            RemoteModelType.GoogleG9N9N or RemoteModelType.GoogleZTKAIR57 =>
                [
                    RemoteButton.Power, RemoteButton.Up, RemoteButton.Left, RemoteButton.Ok, RemoteButton.Right, RemoteButton.Down,
                    RemoteButton.Back, RemoteButton.Home, RemoteButton.VolumeUp, RemoteButton.VolumeDown, RemoteButton.Mute,
                    RemoteButton.YouTube, RemoteButton.Netflix, RemoteButton.Input
                ],
            RemoteModelType.GoogleGY3LE =>
                [
                    RemoteButton.Power, RemoteButton.Up, RemoteButton.Left, RemoteButton.Ok, RemoteButton.Right, RemoteButton.Down,
                    RemoteButton.Back, RemoteButton.Home, RemoteButton.VolumeUp, RemoteButton.VolumeDown, RemoteButton.Mute,
                    RemoteButton.YouTube, RemoteButton.Netflix, RemoteButton.Custom
                ],
            RemoteModelType.T1Remote =>
                [
                    RemoteButton.Power, RemoteButton.Back, RemoteButton.Home, RemoteButton.Menu,
                    RemoteButton.VolumeUp, RemoteButton.VolumeDown, RemoteButton.Mute
                ],
            RemoteModelType.OnnVoiceRemote => BackupButtonKeys.GetMappingButtons(modelType).ToArray(),
            RemoteModelType.G10SProBT =>
                [
                    RemoteButton.Power, RemoteButton.PlayPause,
                    RemoteButton.Up, RemoteButton.Left, RemoteButton.Ok, RemoteButton.Right, RemoteButton.Down,
                    RemoteButton.Back, RemoteButton.Home, RemoteButton.Menu,
                    RemoteButton.PageUp, RemoteButton.PageDown,
                    RemoteButton.VolumeUp, RemoteButton.VolumeDown, RemoteButton.Delete, RemoteButton.Mute
                ],
            _ => ownerMappings.Select(m => m.Button).ToArray()
        };
    }

    private void OnMappingItemModified(RemoteDevice ownerDevice)
    {
        if (!_config.Current.Devices.Contains(ownerDevice))
        {
            _drafts.Remove(ownerDevice.Id);
            return;
        }

        if (!_drafts.TryGetValue(ownerDevice.Id, out var ownerDraft))
        {
            return;
        }

        if (ReferenceEquals(SelectedDevice, ownerDevice))
        {
            MappingRevision++;
            OnPropertyChanged(nameof(MappingRevision));
            OnPropertyChanged(nameof(GestureTabs));
            CanvasStateChanged?.Invoke();
        }

        var visibleButtons = ownerDraft.Select(i => i.Button).ToHashSet();
        var merged = (ownerDevice.Mappings ?? []).Where(m => !visibleButtons.Contains(m.Button))
            .Concat(ownerDraft.Select(i => i.Source)).ToList();
        _config.Update(cfg =>
        {
            if (cfg.Devices.Contains(ownerDevice))
            {
                ownerDevice.Mappings = merged;
            }
        });
        MappingsChanged?.Invoke();
    }

    [RelayCommand]
    public void SaveMappings()
    {
        if (IsApplicationMapping) return;
        var selectedDev = SelectedDevice;
        if (selectedDev != null && _config.Current.Devices.Contains(selectedDev))
        {
            var sourceItems = _drafts.TryGetValue(selectedDev.Id, out var draft) ? draft : CurrentMappings.ToList();
            var visibleButtons = sourceItems.Select(i => i.Button).ToHashSet();
            var merged = (selectedDev.Mappings ?? []).Where(m => !visibleButtons.Contains(m.Button))
                .Concat(sourceItems.Select(i => i.Source)).ToList();
            _config.Update(cfg =>
            {
                if (cfg.Devices.Contains(selectedDev))
                {
                    selectedDev.Mappings = merged;
                }
            });
            MappingsChanged?.Invoke();
        }
    }

    private MappingGestureViewModel? GetEditingGesture() => _edit?.Field ?? GetSavedGesture();

    private MappingGestureViewModel? GetSavedGesture()
    {
        if (EditingButton is not { } btn || EditingTrigger is not { } trig) return null;
        if (IsShortcutWheelEditing)
            return trig == ButtonTrigger.SingleClick && EditingWheelButton == btn ? GetWheelGesture(btn) : null;
        return CurrentMappings.FirstOrDefault(m => m.Button == btn)?.GetGesture(trig);
    }

    private void SyncSubEditorInputs(ConfiguredButtonAction configured)
    {
        _isSyncingSubEditorInputs = true;
        try
        {
            CustomShortcutInput = configured.Shortcut ?? string.Empty;
            ShortcutValidationError = string.Empty;

            SequenceCustomDelayInput = configured.EffectiveSecondaryShortcutDelayMs.ToString(CultureInfo.InvariantCulture);
            IsSequenceDelayExpanded = false;
            RefreshSequenceDelayPresets(configured.EffectiveSecondaryShortcutDelayMs);

            UrlInput = configured.Url ?? string.Empty;
            UrlTestFeedback = string.Empty;
            OnPropertyChanged(nameof(HasUrlInput));
            OnPropertyChanged(nameof(IsUrlValid));
            OnPropertyChanged(nameof(ShowInvalidUrlHint));

            SnippetInput = configured.Text ?? string.Empty;

            CustomApplicationArgumentsInput = configured.Arguments ?? string.Empty;
            IsCustomApplicationArgumentsExpanded = !string.IsNullOrWhiteSpace(configured.Arguments);
            OnPropertyChanged(nameof(HasCustomApplicationArgumentsInput));
        }
        finally
        {
            _isSyncingSubEditorInputs = false;
        }
    }

    private void RefreshSequenceDelayPresets(int? effectiveDelayMs = null)
    {
        int active = effectiveDelayMs ?? SequenceEffectiveDelayMs;
        SequenceDelayPresets.Clear();
        foreach (int preset in ShortcutSequenceDelayPolicy.PresetDelaysMs)
        {
            SequenceDelayPresets.Add(new DelayPresetItemViewModel
            {
                DelayMs = preset,
                IsSelected = active == preset
            });
        }
    }

    private void RefreshEditorCollections()
    {
        _pickerOptions.Clear();
        VisibleCategories.Clear();
        VisibleActionOptions.Clear();
        CustomApplications.Clear();

        if (EditingButton is not { } btn || EditingTrigger is not { } trig || IsNativeKeyboardLocked) return;

        var modelType = SelectedDevice?.ModelType;
        var visibleCats = GetVisibleCategoriesForEdit(btn, trig);
        if (!visibleCats.Contains(SelectedCategory))
        {
            SelectedCategory = ButtonActionCategory.BasicKeys;
        }

        foreach (var cat in visibleCats)
        {
            VisibleCategories.Add(new CategoryFilterItemViewModel
            {
                Category = cat,
                Title = ButtonActionCatalog.GetCategoryDisplayName(cat),
                IsSelected = cat == SelectedCategory
            });
        }

        var installedApps = _installedAppsOverride ?? WindowsApplicationLauncher.DetectInstalledPresetApplications();
        var currentAction = EditingConfiguredAction.Action;
        var modes = _config.Current.VoiceInputModes;
        var pickerActions = ButtonActionCatalog.GetPickerActions(
            installedApps, currentAction, btn, trig, modelType, modes.Entries.Count);
        if (IsShortcutWheelEditing)
        {
            pickerActions = pickerActions.Where(action => ShortcutWheel.Allows(action)).ToArray();
        }

        OnPropertyChanged(nameof(ActionCategories));
        foreach (var action in pickerActions.OrderByDescending(a => a == ButtonAction.OpenCustomApplication))
        {
            var preset = ButtonActionCatalog.GetPresetApplication(action);
            bool available = preset == null || installedApps.Contains(preset.Value);
            string title = ButtonActionCatalog.GetDisplayName(action) + (available ? string.Empty : AppLocalization.Get("Mapping_NotInstalledSuffix"));
            string? badge = action == ButtonAction.DirectPassthrough
                ? ButtonActionCatalog.GetDirectPassthroughBadgeLabel(btn, modelType, EditingSingleClick)
                : ButtonActionCatalog.GetShortcutBadge(action);
            _pickerOptions.Add(new ActionOptionViewModel
            {
                Action = action,
                DisplayName = title,
                ShortcutBadge = badge,
                IsSelected = currentAction == action,
                IsAvailable = available
            });
        }

        FilterPickerOptions();
        string? selectedProfileId = EditingConfiguredAction.ApplicationProfileId;
        foreach (var profile in EditorApplications)
        {
            CustomApplications.Add(new CustomApplicationItemViewModel
            {
                Id = profile.Id,
                DisplayName = profile.DisplayName,
                ExecutablePath = profile.ExecutablePath,
                IsSelected = string.Equals(profile.Id, selectedProfileId, StringComparison.Ordinal),
                IsPending = profile == _edit?.PendingApplication,
                IsInstalled = IsCustomApplicationInstalled(profile)
            });
        }
    }

    private void RefreshPassthroughKeyOptions()
    {
        _passthroughKeyOptionsCache = null;
        _passthroughKeyOptionsButton = null;
        _passthroughKeyOptionsLanguage = null;
        OnPropertyChanged(nameof(PassthroughKeyOptions));
    }

    private void NotifyEditorProperties()
    {
        NotifyDetailProperties();
        OnPropertyChanged(nameof(ShowRestoreEditingDefault));
        OnPropertyChanged(nameof(CanRestoreEditingDefault));
        NotifyForm();
        OnPropertyChanged(nameof(EditingTriggerDisplayName));
        OnPropertyChanged(nameof(IsEditingSingleClick));
        OnPropertyChanged(nameof(IsEditingDoubleClick));
        OnPropertyChanged(nameof(IsEditingLongPress));
        OnPropertyChanged(nameof(EditingConfiguredAction));
        OnPropertyChanged(nameof(IsNativeKeyboardLocked));
        OnPropertyChanged(nameof(IsEditingSingleClickOnly));
        OnPropertyChanged(nameof(ShowSecondaryTriggerTabs));
        OnPropertyChanged(nameof(CanSelectDoubleClick));
        OnPropertyChanged(nameof(CanSelectLongPress));
        OnPropertyChanged(nameof(ShowClearEditingAction));
        OnPropertyChanged(nameof(CanClearEditingAction));
        OnPropertyChanged(nameof(ClearEditingActionLabel));
        OnPropertyChanged(nameof(ClearEditingActionToolTip));
        OnPropertyChanged(nameof(IsEditingDisabled));
        OnPropertyChanged(nameof(IsDirectPassthroughLockActive));
        OnPropertyChanged(nameof(ShowLongPressHoldRepeatOption));
        OnPropertyChanged(nameof(IsHoldRepeatSelected));
        OnPropertyChanged(nameof(ShowRepeatNeedsClickWarning));
        OnPropertyChanged(nameof(ShowCategoryGrid));
        OnPropertyChanged(nameof(ActionGridColumns));
        OnPropertyChanged(nameof(ShowDirectPassthroughHelp));
        OnPropertyChanged(nameof(DirectPassthroughHelpText));
        OnPropertyChanged(nameof(DirectPassthroughActiveNote));
        OnPropertyChanged(nameof(ShowDirectPassthroughKeyEditor));
        OnPropertyChanged(nameof(SelectedPassthroughKeyUsage));
        OnPropertyChanged(nameof(ShowGenericActionGrid));
        OnPropertyChanged(nameof(ShowPhraseActionRow));
        OnPropertyChanged(nameof(PhraseOpenOption));
        OnPropertyChanged(nameof(PhraseSnippetOption));
        OnPropertyChanged(nameof(HasPhraseOpenOption));
        OnPropertyChanged(nameof(HasPhraseSnippetOption));
        OnPropertyChanged(nameof(PhraseWheelOption));
        OnPropertyChanged(nameof(HasPhraseWheelOption));
        OnPropertyChanged(nameof(ShowShortcutWheelEditor));
        OnPropertyChanged(nameof(ShowDetailHeader));
        OnPropertyChanged(nameof(IsShortcutWheelEditing));
        OnPropertyChanged(nameof(EditingWheelButton));
        OnPropertyChanged(nameof(WheelSelectedButton));
        OnPropertyChanged(nameof(WheelButtons));
        OnPropertyChanged(nameof(WheelLabels));
        OnPropertyChanged(nameof(ShortcutWheelModeTitle));
        OnPropertyChanged(nameof(ShortcutWheelScopeLabel));
        OnPropertyChanged(nameof(ShortcutWheelSelectedRemoteText));
        OnPropertyChanged(nameof(ShowCustomShortcutEditor));
        OnPropertyChanged(nameof(ShowCustomShortcutSequenceEditor));
        OnPropertyChanged(nameof(ShowVoiceModeEditor));
        OnPropertyChanged(nameof(VoiceModeChoices));
        OnPropertyChanged(nameof(TargetVoiceModeIndex));
        OnPropertyChanged(nameof(HasVoiceModeChoices));
        OnPropertyChanged(nameof(ShowVoiceModePlaceholder));
        OnPropertyChanged(nameof(VoiceModePlaceholder));
        OnPropertyChanged(nameof(ShowOpenUrlEditor));
        OnPropertyChanged(nameof(ShowTextSnippetEditor));
        OnPropertyChanged(nameof(ShowCustomApplicationEditor));
        OnPropertyChanged(nameof(CustomShortcutDisplay));
        OnPropertyChanged(nameof(HasCustomShortcutValue));
        OnPropertyChanged(nameof(HasSequenceFirstShortcut));
        OnPropertyChanged(nameof(SequenceFirstShortcutDisplay));
        OnPropertyChanged(nameof(HasSequenceSecondShortcut));
        OnPropertyChanged(nameof(SequenceSecondShortcutDisplay));
        OnPropertyChanged(nameof(ShowSequenceIncompleteHint));
        OnPropertyChanged(nameof(SequenceEffectiveDelayMs));
        OnPropertyChanged(nameof(IsSequenceDelayHighlighted));
        OnPropertyChanged(nameof(SequenceDelaySummaryText));
        OnPropertyChanged(nameof(CanApplySequenceCustomDelay));
        OnPropertyChanged(nameof(IsSequenceCustomDelayInvalid));
        OnPropertyChanged(nameof(SelectedCustomApplication));
        OnPropertyChanged(nameof(HasSelectedCustomApplication));
        OnPropertyChanged(nameof(CanEditCustomApplicationArguments));
        OnPropertyChanged(nameof(HasCustomApplicationArgumentsInput));
        OnPropertyChanged(nameof(TriggerTimingHint));
        OnPropertyChanged(nameof(IsTriggerTimingWarning));
        OnPropertyChanged(nameof(HasTriggerTimingHint));
    }
}
