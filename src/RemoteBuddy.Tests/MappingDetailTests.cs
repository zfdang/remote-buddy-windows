// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using RemoteBuddy.App.Converters;
using RemoteBuddy.App.Views.Controls;
using RemoteBuddy.App.Views.Pages;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public sealed class MappingDetailTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"rb-detail-{Guid.NewGuid():N}.json");
    private readonly MappingViewModel _vm;

    public MappingDetailTests()
    {
        var config = new ConfigService(_path);
        foreach (var model in new[] { RemoteModelType.GoogleG9N9N, RemoteModelType.G10SProBT })
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = model.ToString(), ModelType = model, Mappings = RemoteDevice.CreateDefaultMappings(model)
            });
        config.Current.SelectedDeviceId = config.Current.Devices[0].Id;
        _vm = new MappingViewModel(config);
        _vm.SetInstalledApplicationsForTest(new HashSet<PresetApplication>());
    }

    [Theory]
    [InlineData(ButtonAction.ScrollUp)]
    [InlineData(ButtonAction.ScrollDown)]
    public void ScrollTargetIsStagedAndClearedWhenChangingAction(ButtonAction action)
    {
        var config = new ConfigService(_path);
        config.Current.Devices.Add(new RemoteDevice
        {
            Id = "scroll", ModelType = RemoteModelType.GoogleG9N9N,
            Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
        });
        config.Current.SelectedDeviceId = "scroll";
        var vm = new MappingViewModel(config);
        vm.BeginEdit(RemoteButton.Back, ButtonTrigger.SingleClick);
        vm.SelectAction(action);
        Assert.True(vm.ShowScrollEditor);
        Assert.Equal(0, vm.ScrollTargetIndex);
        vm.ScrollTargetIndex = 1;
        Assert.False(vm.GetConfiguredAction(RemoteButton.Back, ButtonTrigger.SingleClick).ScrollAtPointer);
        Assert.True(vm.CanApplyForm);
        vm.ApplyForm();
        Assert.True(vm.GetConfiguredAction(RemoteButton.Back, ButtonTrigger.SingleClick).ScrollAtPointer);
        Assert.Contains(AppLocalization.Get("Mapping_ScrollPointerSuffix"),
            vm.GetActionSummary(RemoteButton.Back, ButtonTrigger.SingleClick));
        vm.SelectAction(ButtonAction.ArrowUp);
        Assert.False(vm.ShowScrollEditor);
        Assert.False(vm.GetConfiguredAction(RemoteButton.Back, ButtonTrigger.SingleClick).ScrollAtPointer);
    }

    [Fact]
    public void OverrideBadgeRefreshesTooltipAndAccessibleNameOnLanguageChange()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var previous = AppLocalization.LanguageSetting;
            try
            {
                AppLocalization.SetLanguage(AppLocalization.EnglishCode);
                var badge = new MappingOverrideBadge();
                Assert.Equal(MappingOverrideBadge.DefaultHitWidth, badge.Width);
                Assert.Equal(MappingOverrideBadge.DefaultHitHeight, badge.Height);
                Assert.Equal(MappingOverrideBadge.TooltipInitialShowDelayMs, ToolTipService.GetInitialShowDelay(badge));
                foreach (var language in new[] { AppLocalization.EnglishCode, AppLocalization.ChineseCode, AppLocalization.EnglishCode })
                {
                    AppLocalization.SetLanguage(language);
                    var expected = AppLocalization.Get("Canvas_GlobalOverrideTip");
                    Assert.Equal(expected, badge.ToolTip);
                    Assert.Equal(expected, AutomationProperties.GetName(badge));
                }
            }
            catch (Exception ex) { failure = ex; }
            finally { AppLocalization.SetLanguage(previous); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void GlobalBadgeTracksOtherGesturesAndDisappearsInAppScope()
    {
        const RemoteButton button = RemoteButton.YouTube;
        Assert.False(_vm.ShowsGlobalOverrideBadge(button));
        _vm.AddApplicationMapping(@"C:\Apps\demo.exe");
        _vm.BeginEdit(button, ButtonTrigger.DoubleClick);
        _vm.SelectAction(ButtonAction.Copy);
        Assert.True(_vm.DiffersFromDefaultMapping(button, ButtonTrigger.DoubleClick));
        Assert.False(_vm.ShowEditorOverrideBadge);

        var app = _vm.SelectedApplicationScope;
        _vm.SelectedApplicationScope = _vm.ApplicationScopes[0];
        _vm.BeginEdit(button, ButtonTrigger.SingleClick);
        Assert.True(_vm.ShowsGlobalOverrideBadge(button));
        Assert.True(_vm.ShowEditorOverrideBadge);
        Assert.False(_vm.ShowsGlobalOverrideBadge(RemoteButton.Back));
        _vm.SelectedApplicationScope = app;
        Assert.False(_vm.ShowEditorOverrideBadge);
        _vm.RemoveApplicationMapping();
        Assert.False(_vm.ShowsGlobalOverrideBadge(button));
    }

    [Fact]
    public void VoiceModeChoiceIsSearchableAndSavesTheNumberedAction()
    {
        var config = new ConfigService(_path);
        config.Current.Devices.Add(new RemoteDevice
        {
            Id = "voice", ModelType = RemoteModelType.GoogleG9N9N,
            Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
        });
        config.Current.SelectedDeviceId = "voice";
        Assert.True(config.Current.VoiceInputModes.Save(new VoiceInputMode
        {
            Tool = TargetInputTool.DoubaoInput, Shortcut = "Ctrl+F8", Name = "豆包翻译"
        }, 0));
        Assert.True(config.Current.VoiceInputModes.Save(new VoiceInputMode
        {
            Tool = TargetInputTool.DoubaoInput, Shortcut = "Ctrl+F9", Name = "豆包整理"
        }, 1));
        var vm = new MappingViewModel(config);
        vm.SetInstalledApplicationsForTest(new HashSet<PresetApplication>());
        vm.BeginEdit(RemoteButton.Back, ButtonTrigger.SingleClick);
        vm.SelectCategory(ButtonActionCategory.Voice);
        Assert.Equal(new[] { ButtonAction.CycleVoiceInputMode, ButtonAction.SelectVoiceMode },
            vm.VisibleActionOptions.Select(item => item.Action));
        vm.ActionSearch = "豆包翻译";
        var option = Assert.Single(vm.VisibleActionOptions);
        var original = vm.GetConfiguredAction(RemoteButton.Back, ButtonTrigger.SingleClick).Clone();
        vm.SelectAction(option.Action);
        Assert.True(vm.ShowVoiceModeEditor);
        Assert.True(vm.HasVoiceModeChoices);
        Assert.True(vm.ShowVoiceModePlaceholder);
        Assert.Equal(AppLocalization.Get("VoiceMode_Choose"), vm.VoiceModePlaceholder);
        Assert.Equal(new[] { "1 · 豆包翻译", "2 · 豆包整理" }, vm.VoiceModeChoices);
        Assert.False(vm.CanApplyForm);
        vm.TargetVoiceModeIndex = 4;
        Assert.False(vm.CanApplyForm);
        vm.TargetVoiceModeIndex = 0;
        Assert.False(vm.ShowVoiceModePlaceholder);
        Assert.True(vm.CanApplyForm);
        vm.CancelForm();
        Assert.Equal(original, vm.GetConfiguredAction(RemoteButton.Back, ButtonTrigger.SingleClick));
        vm.SelectAction(option.Action);
        vm.TargetVoiceModeIndex = 0;
        vm.ApplyForm();
        Assert.Contains("豆包翻译", vm.GetActionSummary(RemoteButton.Back, ButtonTrigger.SingleClick));
        Assert.Equal(0, vm.GetConfiguredAction(RemoteButton.Back, ButtonTrigger.SingleClick).VoiceModeIndex);
        vm.BeginEdit(RemoteButton.Back, ButtonTrigger.LongPress);
        vm.SelectAction(option.Action);
        vm.TargetVoiceModeIndex = 1;
        vm.ApplyForm();
        Assert.Equal(1, vm.GetConfiguredAction(RemoteButton.Back, ButtonTrigger.LongPress).VoiceModeIndex);
        vm.BeginEdit(RemoteButton.Back, ButtonTrigger.SingleClick);
        Assert.Equal(0, vm.TargetVoiceModeIndex);
        Assert.False(vm.ShowVoiceModePlaceholder);

        // A saved direct mode whose slot no longer exists displays the Unavailable placeholder.
        config.Current.Devices[0].Mappings
            .Single(m => m.Button == RemoteButton.Back)
            .SetConfiguredAction(ButtonTrigger.DoubleClick, new ConfiguredButtonAction
            {
                Action = ButtonAction.SelectVoiceMode,
                VoiceModeIndex = 4
            });
        var reloadedVm = new MappingViewModel(config);
        reloadedVm.SetInstalledApplicationsForTest(new HashSet<PresetApplication>());
        reloadedVm.BeginEdit(RemoteButton.Back, ButtonTrigger.DoubleClick);
        Assert.True(reloadedVm.ShowVoiceModeEditor);
        Assert.Equal(-1, reloadedVm.TargetVoiceModeIndex);
        Assert.True(reloadedVm.ShowVoiceModePlaceholder);
        Assert.Equal(AppLocalization.Get("VoiceMode_Unavailable"), reloadedVm.VoiceModePlaceholder);
    }

    [Fact]
    public void BehaviorSwitchesLeaveOtherGesturesIntact()
    {
        _vm.BeginEdit(RemoteButton.Up, ButtonTrigger.DoubleClick);
        Assert.Equal(new[] { ButtonTrigger.SingleClick, ButtonTrigger.DoubleClick, ButtonTrigger.LongPress },
            _vm.GestureTabs.Select(tab => tab.Trigger));
        _vm.ClearEditingAction();
        Assert.True(_vm.ShowDisabled);
        Assert.False(_vm.ShowBrowser);
        _vm.BrowseActionsCommand.Execute(null);
        Assert.True(_vm.ShowBrowser);
        Assert.Equal(ButtonAction.Disabled, _vm.GetConfiguredAction(RemoteButton.Up, ButtonTrigger.DoubleClick).Action);
        _vm.SelectAction(ButtonAction.Copy);
        Assert.False(_vm.ShowFormFooter);
        _vm.SwitchEditingTrigger(ButtonTrigger.SingleClick);
        _vm.SelectAction(ButtonAction.DirectPassthrough);
        Assert.True(_vm.ShowPassthrough);
        Assert.False(_vm.ShowBrowser);
        Assert.All(_vm.GestureTabs.Skip(1), tab => Assert.True(tab.Locked));
        _vm.ViewGesture(ButtonTrigger.DoubleClick);
        Assert.True(_vm.IsDirectPassthroughLockActive);
        Assert.Contains("Ctrl+C", _vm.RetainedGestureSummary);
        Assert.False(_vm.ShowBrowser);
        _vm.ClearEditingAction();
        _vm.ViewGesture(ButtonTrigger.LongPress);
        Assert.True(_vm.IsDirectPassthroughLockActive);
        Assert.False(_vm.ShowRepeat);
        _vm.ViewGesture(ButtonTrigger.SingleClick);
        _vm.SelectAction(ButtonAction.ArrowUp);
        Assert.All(_vm.GestureTabs, tab => Assert.False(tab.Locked));
        Assert.Equal(ButtonAction.Copy, _vm.GetConfiguredAction(RemoteButton.Up, ButtonTrigger.DoubleClick).Action);
    }

    [Fact]
    public void SearchAndCancelledNavigationKeepDraftAndOriginalMappingSeparate()
    {
        _vm.BeginEdit(RemoteButton.Back, ButtonTrigger.SingleClick);
        _vm.SelectCategory(ButtonActionCategory.Links);
        Assert.True(_vm.ShowOpenUrlEditor);
        Assert.False(_vm.ShowGenericActionGrid);
        _vm.UrlInput = "https://example.org/path";
        _vm.ActionSearch = "Ctrl+C";
        Assert.Contains(_vm.VisibleActionOptions, option => option.Action == ButtonAction.Copy);
        Assert.False(_vm.ShowParameters);
        Assert.True(_vm.ShowFormFooter);
        _vm.ConfirmDiscard = () => false;
        _vm.SwitchEditingTrigger(ButtonTrigger.LongPress);
        _vm.DetailDevice = _vm.Devices[1];
        _vm.ReturnToOverviewCommand.Execute(null);
        Assert.Same(_vm.Devices[0], _vm.SelectedDevice);
        Assert.Equal(ButtonTrigger.SingleClick, _vm.EditingTrigger);
        _vm.ClearActionSearchCommand.Execute(null);
        Assert.True(_vm.CanApplyForm);
        Assert.Equal("https://example.org/path", _vm.UrlInput);
        Assert.Equal(ButtonAction.Escape, _vm.GetConfiguredAction(RemoteButton.Back, ButtonTrigger.SingleClick).Action);
        _vm.CancelForm();
        Assert.False(_vm.ShowFormFooter);
        Assert.Equal(ButtonAction.Escape, _vm.EditingConfiguredAction.Action);
    }

    [Fact]
    public void DeviceSwitchKeepsSupportedTargetsAndFallsBackForMissingOnes()
    {
        _vm.BeginEdit(RemoteButton.Back, ButtonTrigger.LongPress);
        _vm.DetailDevice = _vm.Devices[1];
        Assert.Equal(RemoteButton.Back, _vm.EditorKey);
        Assert.Equal(ButtonTrigger.SingleClick, Assert.Single(_vm.GestureTabs).Trigger);
        _vm.DetailDevice = _vm.Devices[0];
        _vm.EditorKey = RemoteButton.YouTube;
        _vm.DetailDevice = _vm.Devices[1];
        Assert.True(_vm.ShowOverview);
    }

    [Fact]
    public void DeletingAnApplicationReconcilesTheSavedAndProposedSelections()
    {
        _vm.BeginEdit(RemoteButton.Back, ButtonTrigger.SingleClick);
        _vm.SelectAction(ButtonAction.OpenCustomApplication);
        _vm.AddCustomApplication(@"C:\Apps\First.exe");
        _vm.ApplyForm();
        var first = _vm.SelectedCustomApplication!.Id;
        _vm.AddCustomApplication(@"C:\Apps\Second.exe");
        _vm.DeleteCustomApplication(_vm.SelectedCustomApplication!.Id);
        Assert.Equal(first, _vm.SelectedCustomApplication!.Id);
        Assert.False(_vm.HasFieldChanges);
        _vm.AddCustomApplication(@"C:\Apps\Third.exe");
        var third = _vm.SelectedCustomApplication!.Id;
        _vm.DeleteCustomApplication(first);
        Assert.True(_vm.CanApplyForm);
        _vm.ApplyForm();
        Assert.Equal(third, _vm.GetConfiguredAction(RemoteButton.Back, ButtonTrigger.SingleClick).ApplicationProfileId);
    }

    [Theory]
    [InlineData(AppLocalization.EnglishCode, 172)]
    [InlineData(AppLocalization.ChineseCode, 146)]
    public void NarrowDetailKeepsBehaviorBarAndApplyButtonInPlace(string language, double categoryWidth)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var previous = AppLocalization.LanguageSetting;
            try
            {
                AppLocalization.SetLanguage(language);
                var resources = new ResourceDictionary
                {
                    [typeof(Button)] = new Style(typeof(Button)),
                    ["HeaderLinkButtonStyle"] = new Style(typeof(Button)),
                    ["DangerOutlineButtonStyle"] = new Style(typeof(Button)),
                    ["BoolToVisibilityConverter"] = new BoolToVisibilityConverter(),
                    ["StringToVisibilityConverter"] = new StringToVisibilityConverter()
                };
                _vm.BeginEdit(RemoteButton.Up, ButtonTrigger.SingleClick);
                var page = new MappingPage(resources) { DataContext = _vm };
                var size = new Size(600, 500);
                Rect Bounds(FrameworkElement element)
                {
                    page.Measure(size);
                    page.Arrange(new Rect(size));
                    page.UpdateLayout();
                    return new Rect(element.TranslatePoint(new Point(), page), element.RenderSize);
                }

                var bar = Bounds(page.BehaviorBar);
                Assert.True(bar.Width > 500 && bar.Height >= 38);
                Assert.Equal(3, page.GestureSelector.Items.Count);
                Assert.Equal(categoryWidth, page.CategoryColumn.ActualWidth);
                Assert.Equal(new CornerRadius(0, 8, 8, 8), page.BehaviorPanel.CornerRadius);
                _vm.ViewGesture(ButtonTrigger.DoubleClick);
                Assert.Equal(new CornerRadius(8), page.BehaviorPanel.CornerRadius);
                Assert.True(Bounds(page.DetailDescriptionText).Right > size.Width - 40);
                _vm.ViewGesture(ButtonTrigger.LongPress);
                Assert.Equal(new CornerRadius(8, 0, 8, 8), page.BehaviorPanel.CornerRadius);
                _vm.ViewGesture(ButtonTrigger.SingleClick);
                _vm.SelectAction(ButtonAction.DirectPassthrough);
                Assert.Equal(bar, Bounds(page.BehaviorBar));
                _vm.ViewGesture(ButtonTrigger.DoubleClick);
                Assert.Equal(Visibility.Collapsed, page.BehaviorBar.Visibility);
                _vm.ViewGesture(ButtonTrigger.SingleClick);
                _vm.ClearEditingAction();
                Assert.Equal(bar, Bounds(page.BehaviorBar));
                Assert.Equal(Visibility.Collapsed, ((FrameworkElement)page.ActionScroll.Parent).Visibility);

                _vm.BrowseActionsCommand.Execute(null);
                _vm.SelectAction(ButtonAction.CustomShortcutSequence);
                _vm.ToggleSequenceDelayEditor();
                var apply = Bounds(page.ApplyButton);
                Assert.True(apply.Height > 0 && apply.Bottom <= size.Height);
                Assert.True(page.ActionScroll.ScrollableHeight > 0);
                page.ActionScroll.ScrollToEnd();
                Assert.Equal(apply, Bounds(page.ApplyButton));
                Assert.True(page.ActionScroll.VerticalOffset > 0);
                Assert.Equal(bar, Bounds(page.BehaviorBar));
                _vm.DetailDevice = _vm.Devices[1];
                _vm.EditorKey = RemoteButton.Back;
                Assert.Equal(new CornerRadius(0, 0, 8, 8), page.BehaviorPanel.CornerRadius);
                Assert.Equal(_vm.RestoreSummary, page.RestoreButton.Content);
                page.RestoreButton.Content = "Reset";
                var shortDescription = Bounds(page.DetailDescriptionText);
                page.RestoreButton.Content = new string('W', 60);
                var narrow = Bounds(page.RestoreButton);
                var cappedDescription = Bounds(page.DetailDescriptionText);
                Assert.True(shortDescription.Width > cappedDescription.Width);
                Assert.True(narrow.Right <= size.Width);
                size = new Size(1050, 500);
                var wide = Bounds(page.RestoreButton);
                Assert.True(wide.Width > 260 && wide.Width > narrow.Width,
                    $"language={language} narrow={narrow.Width:F1} wide={wide.Width:F1} cappedDesc={cappedDescription.Width:F1} size={size.Width:F1}");
                Assert.True(wide.Right <= size.Width);
                page.DataContext = null;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                AppLocalization.SetLanguage(previous);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Theory]
    [InlineData(ButtonTrigger.DoubleClick, ButtonAction.Disabled)]
    [InlineData(ButtonTrigger.SingleClick, ButtonAction.DirectPassthrough)]
    [InlineData(ButtonTrigger.LongPress, ButtonAction.RepeatSingleClick)]
    public void CancelKeepsBrowsingWithoutChangingTheSavedBehavior(ButtonTrigger trigger, ButtonAction saved)
    {
        _vm.BeginEdit(RemoteButton.Up, trigger);
        _vm.SelectAction(saved);
        _vm.BrowseActionsCommand.Execute(null);
        _vm.SelectAction(ButtonAction.CustomShortcut);
        _vm.CancelForm();
        Assert.True(_vm.ShowBrowser);
        Assert.Equal(ButtonActionCategory.Custom, _vm.SelectedCategory);
        Assert.False(_vm.ShowFormFooter);
        _vm.SelectCategory(ButtonActionCategory.Links);
        _vm.CancelForm();
        Assert.True(_vm.ShowBrowser);
        Assert.False(_vm.ShowFormFooter);
        Assert.NotEmpty(_vm.ActionGroups);
        Assert.Equal(saved, _vm.GetConfiguredAction(RemoteButton.Up, trigger).Action);
    }

    [Fact]
    public void EscapeClearsSearchThenDiscardsDraftBeforeClosingDetail()
    {
        _vm.BeginEdit(RemoteButton.Back, ButtonTrigger.SingleClick);
        _vm.SelectCategory(ButtonActionCategory.Links);
        _vm.UrlInput = "https://example.org";
        _vm.ActionSearch = "copy";
        _vm.ConfirmDiscard = () => false;
        _vm.HandleEscape();
        Assert.False(_vm.Searching);
        _vm.HandleEscape();
        Assert.True(_vm.ShowFormFooter);
        _vm.ConfirmDiscard = () => true;
        _vm.HandleEscape();
        Assert.False(_vm.ShowFormFooter);
        Assert.True(_vm.IsEditorOpen);
        Assert.Equal(ButtonAction.Escape, _vm.EditingConfiguredAction.Action);
        _vm.HandleEscape();
        Assert.True(_vm.ShowOverview);
    }

    [Fact]
    public void NewApplicationIsLocalToTheDraftUntilApply()
    {
        _vm.BeginEdit(RemoteButton.Up, ButtonTrigger.SingleClick);
        _vm.SelectAction(ButtonAction.Copy);
        _vm.SelectAction(ButtonAction.OpenCustomApplication);
        _vm.AddCustomApplication(@"C:\Apps\Draft.exe");
        Assert.True(Assert.Single(_vm.CustomApplications).IsPending);
        Assert.Empty(new ConfigService(_path).Current.CustomApplications);
        _vm.CancelForm();
        Assert.Empty(_vm.CustomApplications);
        Assert.Equal(ButtonAction.Copy, _vm.EditingConfiguredAction.Action);
        _vm.SelectAction(ButtonAction.OpenCustomApplication);
        _vm.AddCustomApplication(@"C:\Apps\Previous.exe");
        _vm.AddCustomApplication(@"C:\Apps\Final.exe");
        _vm.ApplyForm();
        var config = new ConfigService(_path).Current;
        var profile = Assert.Single(config.CustomApplications);
        Assert.Equal("Final", profile.DisplayName);
        Assert.Equal(profile.Id, config.Devices[0].Mappings.Single(m => m.Button == RemoteButton.Up)
            .GetConfiguredAction(ButtonTrigger.SingleClick).ApplicationProfileId);
    }

    [Theory]
    [InlineData(ButtonTrigger.SingleClick)]
    [InlineData(ButtonTrigger.LongPress)]
    public void RestoreOnlyEnabledForModifiedGlobalMappings(ButtonTrigger trigger)
    {
        _vm.BeginEdit(RemoteButton.Up, trigger);
        Assert.True(_vm.ShowRestoreEditingDefault);
        Assert.False(_vm.CanRestoreEditingDefault);
        _vm.SelectAction(ButtonAction.Copy);
        Assert.True(_vm.CanRestoreEditingDefault);
        _vm.RestoreDefaultAction();
        Assert.False(_vm.CanRestoreEditingDefault);
        _vm.SwitchEditingTrigger(ButtonTrigger.DoubleClick);
        Assert.False(_vm.ShowRestoreEditingDefault);
    }

    [Fact]
    public void ApplicationOverrideTabsUseDistinctAccentAndVoiceCategoryOmitsToggleVoice()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var previous = AppLocalization.LanguageSetting;
            try
            {
                AppLocalization.SetLanguage(AppLocalization.ChineseCode);
                _vm.AddApplicationMapping(@"C:\Apps\chrome.exe");
                _vm.BeginEdit(RemoteButton.Input, ButtonTrigger.LongPress);
                _vm.SelectAction(ButtonAction.CloseWindow);

                var singleTab = _vm.GestureTabs.Single(t => t.Trigger == ButtonTrigger.SingleClick);
                var doubleTab = _vm.GestureTabs.Single(t => t.Trigger == ButtonTrigger.DoubleClick);
                var longTab = _vm.GestureTabs.Single(t => t.Trigger == ButtonTrigger.LongPress);
                Assert.False(singleTab.AppOverride);
                Assert.False(doubleTab.AppOverride);
                Assert.True(longTab.AppOverride);

                var accentBorder = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#AB94FF"));
                var accentBg = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#372951"));
                var selectedBg = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1B3C5E"));
                var selectedBorder = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#3399FF"));
                var secondaryText = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#AAAAAA"));
                var cardBg = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2D2D30"));
                var primaryText = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFFFFF"));

                var resources = new ResourceDictionary
                {
                    [typeof(Button)] = new Style(typeof(Button)),
                    ["HeaderLinkButtonStyle"] = new Style(typeof(Button)),
                    ["DangerOutlineButtonStyle"] = new Style(typeof(Button)),
                    ["BoolToVisibilityConverter"] = new BoolToVisibilityConverter(),
                    ["StringToVisibilityConverter"] = new StringToVisibilityConverter(),
                    ["Palette_AB94FF"] = accentBorder,
                    ["Palette_372951"] = accentBg,
                    ["Palette_1B3C5E"] = selectedBg,
                    ["Palette_3399FF"] = selectedBorder,
                    ["SecondaryTextBrush"] = secondaryText,
                    ["CardBackgroundBrush"] = cardBg,
                    ["PrimaryTextBrush"] = primaryText
                };

                var page = new MappingPage(resources) { DataContext = _vm };
                void Layout()
                {
                    var size = new Size(900, 600);
                    page.Measure(size);
                    page.Arrange(new Rect(size));
                    page.UpdateLayout();
                }

                static T FindNamedChild<T>(DependencyObject root, string name) where T : FrameworkElement
                {
                    int count = VisualTreeHelper.GetChildrenCount(root);
                    for (int i = 0; i < count; i++)
                    {
                        var child = VisualTreeHelper.GetChild(root, i);
                        if (child is T match && match.Name == name)
                            return match;
                        if (FindNamedChild<T>(child, name) is { } nested)
                            return nested;
                    }
                    return null!;
                }

                static Button FindTabButton(ItemsControl selector, ButtonTrigger trigger)
                {
                    for (int i = 0; i < selector.Items.Count; i++)
                    {
                        var container = (FrameworkElement)selector.ItemContainerGenerator.ContainerFromIndex(i);
                        if (selector.Items[i] is MappingTab tab && tab.Trigger == trigger)
                            return FindButton(container);
                    }
                    throw new InvalidOperationException($"Tab button not found for {trigger}");
                }

                static Button FindButton(DependencyObject root)
                {
                    if (root is Button btn) return btn;
                    int count = VisualTreeHelper.GetChildrenCount(root);
                    for (int i = 0; i < count; i++)
                    {
                        if (FindButton(VisualTreeHelper.GetChild(root, i)) is { } found)
                            return found;
                    }
                    return null!;
                }

                Layout();
                var singleBtn = FindTabButton(page.GestureSelector, ButtonTrigger.SingleClick);
                var doubleBtn = FindTabButton(page.GestureSelector, ButtonTrigger.DoubleClick);
                var longBtn = FindTabButton(page.GestureSelector, ButtonTrigger.LongPress);

                var longScopeText = FindNamedChild<TextBlock>(longBtn, "ScopeText");
                Assert.Same(accentBorder, longScopeText.Foreground);
                Assert.Equal(FontWeights.SemiBold, longScopeText.FontWeight);

                var singleScopeText = FindNamedChild<TextBlock>(singleBtn, "ScopeText");
                Assert.Same(secondaryText, singleScopeText.Foreground);
                Assert.Equal(FontWeights.Normal, singleScopeText.FontWeight);

                // Switch selection to SingleClick so LongPress becomes an unselected app-override tab.
                // Only the ScopeText label changes color; the tab cell itself remains identical to inherited tabs.
                _vm.ViewGesture(ButtonTrigger.SingleClick);
                Layout();

                singleBtn = FindTabButton(page.GestureSelector, ButtonTrigger.SingleClick);
                doubleBtn = FindTabButton(page.GestureSelector, ButtonTrigger.DoubleClick);
                longBtn = FindTabButton(page.GestureSelector, ButtonTrigger.LongPress);

                var longTabBorder = (Border)longBtn.Template.FindName("Tab", longBtn);
                var doubleTabBorder = (Border)doubleBtn.Template.FindName("Tab", doubleBtn);
                Assert.Same(cardBg, longTabBorder.Background);
                Assert.Equal(Brushes.Transparent, longTabBorder.BorderBrush);
                Assert.Same(cardBg, doubleTabBorder.Background);

                // Voice category and search must omit legacy ToggleVoice.
                _vm.SelectCategory(ButtonActionCategory.Voice);
                Assert.Equal(
                    new[] { ButtonAction.CycleVoiceInputMode },
                    _vm.VisibleActionOptions.Select(o => o.Action).ToArray());

                _vm.ActionSearch = "语音";
                Assert.DoesNotContain(_vm.VisibleActionOptions, o => o.Action == ButtonAction.ToggleVoice);
                _vm.ActionSearch = "ToggleVoice";
                Assert.DoesNotContain(_vm.VisibleActionOptions, o => o.Action == ButtonAction.ToggleVoice);

                page.DataContext = null;
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                AppLocalization.SetLanguage(previous);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    public void Dispose()
    {
        File.Delete(_path);
        File.Delete(_path + ".bak");
    }
}
