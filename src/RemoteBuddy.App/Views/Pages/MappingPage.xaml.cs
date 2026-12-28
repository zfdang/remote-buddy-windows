// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.Views.Pages;

public partial class MappingPage : UserControl
{
    private MappingViewModel? _mappingViewModel;
    private readonly VoiceShortcutRecorder _shortcutRecorder = new();

    public MappingPage() : this(null) { }

    internal MappingPage(ResourceDictionary? testResources)
    {
        if (testResources != null) Resources.MergedDictionaries.Add(testResources);
        InitializeComponent();
        MappingCanvasControl.DeferBuildUntilLoaded = true;
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachViewModel();
        AttachViewModel(DataContext as MappingViewModel);
        MappingCanvasControl.DataContext = DataContext;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel(DataContext as MappingViewModel);
        MappingCanvasControl.DataContext = DataContext;
        // Enumerate installed apps only when the mapping page is actually shown.
        (DataContext as MappingViewModel)?.EnsureApplicationsLoaded();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachViewModel();
    }

    private void AttachViewModel(MappingViewModel? vm)
    {
        if (vm == null || ReferenceEquals(_mappingViewModel, vm)) return;
        _mappingViewModel = vm;
        _mappingViewModel.RequestOpenShortcutPicker += OnRequestOpenShortcutPicker;
        _mappingViewModel.ConfirmDiscard = () => ConfirmMappingChange(
            AppLocalization.Get("Mapping_DiscardDetail"), AppLocalization.Get("Mapping_DiscardTitle"));
        _mappingViewModel.PropertyChanged += OnEditorChanged;
    }

    private void DetachViewModel()
    {
        if (_mappingViewModel == null) return;
        _mappingViewModel.RequestOpenShortcutPicker -= OnRequestOpenShortcutPicker;
        _mappingViewModel.ConfirmDiscard = null;
        _mappingViewModel.PropertyChanged -= OnEditorChanged;
        _mappingViewModel = null;
    }

    private void OnEditorChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MappingViewModel.EditingButton) or nameof(MappingViewModel.EditingTrigger)
            or nameof(MappingViewModel.SelectedCategory) or nameof(MappingViewModel.ActionSearch))
            ActionScroll.ScrollToTop();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (_mappingViewModel is not { IsEditorOpen: true } vm ||
            Keyboard.FocusedElement is ToggleButton { IsChecked: true } or ComboBox { IsDropDownOpen: true }) return;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && vm.ShowBrowser)
        {
            ActionSearchBox.Focus();
            ActionSearchBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            vm.HandleEscape();
            e.Handled = true;
        }
    }

    private void OnRequestOpenShortcutPicker(ButtonAction action, string? currentShortcut, bool secondaryStep)
    {
        if (_mappingViewModel == null) return;
        var owner = Window.GetWindow(this);
        var mainVm = owner?.DataContext as MainViewModel;
        if (mainVm != null) mainVm.IsModalConfirmationOpen = true;
        try
        {
            var initialMode = action == ButtonAction.CustomShortcut
                ? _mappingViewModel.EditingConfiguredAction.DeliveryMode
                : ShortcutDeliveryMode.Standard;
            string? titleOverride = action == ButtonAction.CustomShortcutSequence
                ? AppLocalization.Get(secondaryStep
                    ? "Mapping_ShortcutSequence_EditorSecondTitle"
                    : "Mapping_ShortcutSequence_EditorFirstTitle")
                : null;
            var dialog = new ShortcutPickerWindow(
                currentShortcut,
                showUsbIpOption: action == ButtonAction.CustomShortcut,
                initialDeliveryMode: initialMode,
                isAdministrator: mainVm != null ? () => mainVm.IsAdministratorForTest() : null,
                titleOverride: titleOverride)
            {
                Owner = owner
            };
            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.SelectedShortcut))
            {
                _mappingViewModel.ApplyCustomShortcut(dialog.SelectedShortcut, action, dialog.SelectedDeliveryMode, secondaryStep);
            }
        }
        finally
        {
            if (mainVm != null) mainVm.IsModalConfirmationOpen = false;
        }
    }

    private void OpenShortcutPickerDialog(object sender, RoutedEventArgs e)
    {
        _mappingViewModel?.OpenShortcutPicker();
    }

    private void OnBackupMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.IsOpen = true;
        }
    }

    private void OnBackupExportClick(object sender, RoutedEventArgs e) => OpenBackupDialog(BackupDialogMode.Export);
    private void OnBackupImportClick(object sender, RoutedEventArgs e) => OpenBackupDialog(BackupDialogMode.Import);
    private void OnBackupShareClick(object sender, RoutedEventArgs e) => OpenBackupDialog(BackupDialogMode.Share);

    private void OpenBackupDialog(BackupDialogMode mode)
    {
        if (_mappingViewModel is not { CanOpenBackup: true, SelectedDevice: { } device } vm) return;
        var owner = Window.GetWindow(this);
        var mainVm = owner?.DataContext as MainViewModel;
        if (mainVm != null) mainVm.IsModalConfirmationOpen = true;
        try
        {
            var dialogVm = BackupDialogViewModel.ForMappings(vm.Config, device, mode);
            var dialog = new BackupDialogWindow(dialogVm) { Owner = owner };
            if (dialog.ShowDialog() == true && dialog.ImportSucceeded)
            {
                vm.ReloadAfterBackupImport();
            }
        }
        finally
        {
            if (mainVm != null) mainVm.IsModalConfirmationOpen = false;
        }
    }

    private static void FlushFocusedTextBoxBinding()
    {
        if (Keyboard.FocusedElement is TextBox tb)
        {
            tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        }
    }

    private void OnDeviceSelectorPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        FlushFocusedTextBoxBinding();
        Keyboard.ClearFocus();
    }

    private void OnDeviceSelectorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is ComboBox selector && e.Key == Key.Escape && selector.IsDropDownOpen)
        {
            selector.IsDropDownOpen = false;
        }

        // Prevent keyboard/remote arrow or character keys from switching remotes via the selector.
        e.Handled = true;
    }

    private void OnDeviceSelectorSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ClearDeviceSelectorFocus(sender as ComboBox);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => PageScrollViewer?.ScrollToTop());
    }

    private void OnDeviceSelectorDropDownClosed(object sender, EventArgs e)
    {
        ClearDeviceSelectorFocus(sender as ComboBox);
    }

    private void ClearDeviceSelectorFocus(ComboBox? selector)
    {
        if (selector == null) return;

        void ReleaseFocus()
        {
            if (FocusManager.GetFocusScope(selector) is { } scope &&
                (ReferenceEquals(FocusManager.GetFocusedElement(scope), selector) || selector.IsKeyboardFocusWithin))
            {
                FocusManager.SetFocusedElement(scope, null);
            }

            if (selector.IsKeyboardFocusWithin || ReferenceEquals(Keyboard.FocusedElement, selector))
            {
                Keyboard.ClearFocus();
            }
        }

        ReleaseFocus();
        Dispatcher.BeginInvoke(DispatcherPriority.Input, (Action)ReleaseFocus);
    }

    private void OnCategoryButtonClick(object sender, RoutedEventArgs e)
    {
        if (_mappingViewModel != null && sender is Button { Tag: ButtonActionCategory category })
        {
            _mappingViewModel.SelectCategory(category);
        }
    }

    private void OnActionOptionClick(object sender, RoutedEventArgs e)
    {
        if (_mappingViewModel != null && sender is Button { Tag: ButtonAction action })
        {
            _mappingViewModel.SelectAction(action);
        }
    }

    private void ChooseCustomApplication(object sender, RoutedEventArgs e)
    {
        if (_mappingViewModel is { } vm && PickExecutable(allowAllFiles: true) is { } path)
            vm.AddCustomApplication(path);
    }

    private void ChooseMappingApplication(object sender, RoutedEventArgs e)
    {
        if (_mappingViewModel is { } vm && PickExecutable(allowAllFiles: false) is { } path)
            vm.AddApplicationMapping(path);
    }

    private string? PickExecutable(bool allowAllFiles)
    {
        var dialog = new OpenFileDialog
        {
            Title = AppLocalization.Get("Mapping_SelectAppDialogTitle"),
            Filter = AppLocalization.Get(allowAllFiles ? "Mapping_SelectAppFilter_All" : "Mapping_SelectAppFilter_Exe"),
            CheckFileExists = true,
            Multiselect = false
        };
        var owner = Window.GetWindow(this);
        bool? picked = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return picked == true && !string.IsNullOrWhiteSpace(dialog.FileName) ? dialog.FileName : null;
    }

    private void RemoveMappingApplication(object sender, RoutedEventArgs e)
    {
        if (_mappingViewModel is not { IsApplicationMapping: true } vm) return;
        var scope = vm.SelectedApplicationScope;
        if (ConfirmMappingChange(
                AppLocalization.Format("Mapping_RemoveAppConfirmMsg", scope?.Label ?? string.Empty),
                AppLocalization.Get("Mapping_RemoveAppConfirmTitle")) &&
            ReferenceEquals(vm.SelectedApplicationScope, scope))
            vm.RemoveApplicationMapping();
    }

    private void OnSelectCustomAppClick(object sender, RoutedEventArgs e)
    {
        if (_mappingViewModel != null && sender is Button { Tag: string id })
        {
            _mappingViewModel.SelectCustomApplication(id);
        }
    }

    private void OnDeleteCustomAppClick(object sender, RoutedEventArgs e)
    {
        if (_mappingViewModel == null || sender is not Button { Tag: string id }) return;
        int referenceCount = _mappingViewModel.GetCustomApplicationReferenceCount(id);
        if (referenceCount > 0)
        {
            var app = _mappingViewModel.CustomApplications.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.Ordinal));
            string displayName = app?.DisplayName ?? id;
            string message = referenceCount == 1
                ? AppLocalization.Format("Mapping_DeleteCustomAppConfirmMsgSingle", displayName)
                : AppLocalization.Format("Mapping_DeleteCustomAppConfirmMsgMultiple", displayName, referenceCount);
            if (!ConfirmMappingChange(message, AppLocalization.Get("Mapping_DeleteCustomAppConfirmTitle")))
            {
                return;
            }
        }
        _mappingViewModel.DeleteCustomApplication(id);
    }

    private void ConfirmResetAllMappings(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MappingViewModel { SelectedDevice: { } device } vm) return;
        string message = AppLocalization.Format("Mapping_ResetConfirmMsg", device.DisplayName);
        if (ConfirmMappingChange(message, AppLocalization.Get("Mapping_ResetConfirmTitle")) && ReferenceEquals(vm.SelectedDevice, device))
        {
            vm.ResetToDefaults();
        }
    }

    private bool ConfirmMappingChange(string message, string title) =>
        ModalConfirmationDialog.ConfirmWarning(this, message, title);

    private void OnRecordShortcutChecked(object sender, RoutedEventArgs e)
    {
        _shortcutRecorder.Reset();
        if (sender is ToggleButton recorder)
        {
            recorder.Focus();
        }
    }

    private void OnSequenceDelayPresetClick(object sender, RoutedEventArgs e)
    {
        if (_mappingViewModel != null && sender is Button { Tag: int delayMs })
        {
            _mappingViewModel.SelectSequenceDelayPreset(delayMs);
        }
    }

    private void OnSequenceCustomDelayKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && _mappingViewModel is { CanApplySequenceCustomDelay: true } vm)
        {
            e.Handled = true;
            vm.ApplySequenceCustomDelay();
        }
    }

    private void ApplyRecordedShortcut(ToggleButton recorder, string captured)
    {
        if (_mappingViewModel == null) return;
        switch (recorder.Tag as string)
        {
            case "SequenceFirst":
                _mappingViewModel.ApplyCustomShortcut(captured, ButtonAction.CustomShortcutSequence, secondaryStep: false);
                break;
            case "SequenceSecond":
                _mappingViewModel.ApplyCustomShortcut(captured, ButtonAction.CustomShortcutSequence, secondaryStep: true);
                break;
            default:
                _mappingViewModel.ApplyCustomShortcut(captured);
                break;
        }
    }

    private void RecordShortcut(object sender, KeyEventArgs e)
    {
        if (sender is not ToggleButton { IsChecked: true } recorder || _mappingViewModel == null) return;
        e.Handled = true;

        if (_shortcutRecorder.OnKeyDown(e.Key, e.SystemKey, Keyboard.Modifiers, out var captured, out bool cancelled))
        {
            if (cancelled)
            {
                recorder.IsChecked = false;
            }
            else if (!string.IsNullOrEmpty(captured))
            {
                ApplyRecordedShortcut(recorder, captured);
                recorder.IsChecked = false;
            }
        }
    }

    private void RecordShortcutKeyUp(object sender, KeyEventArgs e)
    {
        if (sender is not ToggleButton { IsChecked: true } recorder || _mappingViewModel == null) return;
        e.Handled = true;

        if (_shortcutRecorder.OnKeyUp(e.Key, e.SystemKey, out var captured) && !string.IsNullOrEmpty(captured))
        {
            ApplyRecordedShortcut(recorder, captured);
            recorder.IsChecked = false;
        }
    }

    private void StopRecordingShortcut(object sender, KeyboardFocusChangedEventArgs e)
    {
        _shortcutRecorder.Reset();
        if (sender is ToggleButton recorder) recorder.IsChecked = false;
    }
}
