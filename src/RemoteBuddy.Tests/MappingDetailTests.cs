// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using RemoteBuddy.App.Converters;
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

    public void Dispose()
    {
        File.Delete(_path);
        File.Delete(_path + ".bak");
    }
}
