// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using RemoteBuddy.App.Converters;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.App.Views.Pages;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public sealed class DeviceCardTests
{
    [Fact]
    public void SummaryTracksReportedHardwareAndExcludesAudioAndSoftware()
    {
        var device = new RemoteDevice();
        Assert.Equal(4, device.SpecificationSummary.Count(c => c == '—'));
        var changes = new List<string?>();
        device.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        device.HardwareInformation = new RemoteDeviceInformation(1, ModelNumber: "A0",
            FirmwareRevision: "26.2", HardwareRevision: "PVT", ManufacturerName: "Google", SoftwareRevision: "extra");
        Assert.Contains(nameof(RemoteDevice.SpecificationSummary), changes);
        Assert.Equal($"{AppLocalization.Get("Devices_Details_Manufacturer")} Google · " +
            $"{AppLocalization.Get("Devices_Details_Model")} A0 · " +
            $"{AppLocalization.Get("Devices_Details_Firmware")} 26.2 · " +
            $"{AppLocalization.Get("Devices_Details_Hardware")} PVT", device.SpecificationSummary);
    }

    [Theory]
    [InlineData(RemoteModelType.GoogleG9N9N, null)]
    [InlineData(RemoteModelType.GoogleGY3LE, null)]
    [InlineData(RemoteModelType.GoogleZTKAIR57, null)]
    [InlineData(RemoteModelType.GoogleTVG10, null)]
    [InlineData(RemoteModelType.G10SProBT, "Devices_VoiceToggle")]
    [InlineData(RemoteModelType.T1Remote, "Devices_VoiceToggle")]
    [InlineData(RemoteModelType.XiaomiRC001, "Devices_VoiceMode_HoldToTalk")]
    [InlineData(RemoteModelType.XiaomiRC003, "Devices_VoiceMode_HoldToTalk")]
    [InlineData(RemoteModelType.Unknown, "Devices_VoiceUnknown")]
    public void TriggerMatchesPhysicalRemote(RemoteModelType model, string? key)
    {
        var device = new RemoteDevice { ModelType = model };
        Assert.Equal(key == null, device.SupportsVoiceButtonMode);
        Assert.Equal(key == null ? "" : AppLocalization.Get(key), device.FixedVoiceTrigger);
        Assert.Equal(model != RemoteModelType.Unknown, device.HasUsageGuide);
        Assert.Equal(model != RemoteModelType.Unknown, device.HasDeviceIllustration);
    }

    [Theory]
    [InlineData(RemoteModelType.GoogleG9N9N, "Google")]
    [InlineData(RemoteModelType.GoogleZTKAIR57, "Google")]
    [InlineData(RemoteModelType.GoogleGY3LE, "Streamer")]
    [InlineData(RemoteModelType.GoogleTVG10, "GoogleTVG10")]
    public void GoogleGuideTracksVoiceMode(RemoteModelType model, string topics)
    {
        var device = new RemoteDevice { ModelType = model };
        var smartSteps = device.UsageGuideSteps;
        var changes = new List<string?>();
        device.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        device.IsHoldToTalkMode = true;
        Assert.Contains(nameof(RemoteDevice.GuideTopics), changes);
        Assert.Contains(nameof(RemoteDevice.UsageGuideSteps), changes);
        Assert.Equal(AppLocalization.Get($"Devices_Topics_{topics}Hold"), device.GuideTopics);
        Assert.Equal(smartSteps.Take(2), device.UsageGuideSteps);

        device.IsSmartToggleMode = true;
        Assert.Equal(AppLocalization.Get($"Devices_Topics_{topics}"), device.GuideTopics);
        Assert.Equal(3, device.UsageGuideSteps.Count);
        Assert.Equal(smartSteps, device.UsageGuideSteps);
    }

    [Fact]
    public void CardsStartOpenWithIndependentDetailsAndAnArrowOnlyToggle()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var resources = new ResourceDictionary
                {
                    ["HeaderLinkButtonStyle"] = new Style(typeof(Button)),
                    ["BoolToVisibilityConverter"] = new BoolToVisibilityConverter(),
                    ["ThemeBrushConverter"] = new RemoteBuddy.App.Resources.ThemeBrushConverter(),
                    ["GainToDbTextConverter"] = new GainToDbTextConverter(),
                    ["BatteryLevelDisplayConverter"] = new BatteryLevelDisplayConverter(),
                    ["NotReadFallbackConverter"] = new NotReadFallbackConverter()
                };
                var devices = new[]
                {
                    new RemoteDevice { Id = "first", ModelType = RemoteModelType.XiaomiRC003 },
                    new RemoteDevice { Id = "second", ModelType = RemoteModelType.G10SProBT }
                };
                var page = new DevicesPage(resources)
                {
                    DataContext = new { HasDevices = true, DiscoveredDevices = devices }
                };
                page.Measure(new Size(580, 720));
                page.Arrange(new Rect(0, 0, 580, 720));
                page.UpdateLayout();
                var connect = Assert.Single(Descendants(page).OfType<Button>(),
                    b => b.Name == "ConnectButton" && b.DataContext == devices[0]);
                Assert.Equal(AppLocalization.Get("Devices_Connect"), connect.Content);
                devices[0].ConnectionDisplayState = RemoteConnectionDisplayState.ConnectionFailed;
                page.UpdateLayout();
                Assert.Equal(AppLocalization.Get("Devices_Recovery_RetryBtn"), connect.Content);
                Assert.Same(devices[0], connect.CommandParameter);
                Assert.Single(Descendants(page).OfType<Button>(),
                    b => b.DataContext == devices[0] && Equals(b.Content, AppLocalization.Get("Devices_Recovery_RetryBtn")));

                var controls = Descendants(page).OfType<ToggleButton>().ToList();
                var arrows = controls.Where(b => b.Name == "DeviceToggle").ToList();
                Assert.Equal(2, arrows.Count);
                Assert.All(arrows, arrow =>
                {
                    Assert.True(arrow.IsChecked);
                    Assert.Null(arrow.Content);
                    Assert.InRange(arrow.ActualWidth, 20, 32);
                });
                var specs = controls.Where(b => b.Name == "SpecificationsToggle").ToList();
                Assert.Equal(2, specs.Count);
                Assert.All(specs, b => Assert.False(b.IsChecked));
                specs[0].IsChecked = true;
                arrows[0].IsChecked = false;
                page.UpdateLayout();
                Assert.Equal(Visibility.Visible, connect.Visibility);
                devices[0].ConnectionDisplayState = RemoteConnectionDisplayState.Disconnected;
                page.UpdateLayout();
                Assert.Equal(AppLocalization.Get("Devices_Connect"), connect.Content);
                Assert.True(arrows[1].IsChecked);
                Assert.False(specs[1].IsChecked);
                arrows[0].IsChecked = true;
                Assert.True(specs[0].IsChecked);
                var guides = controls.Where(b => b.Name == "GuideToggle").ToList();
                Assert.Equal(2, guides.Count);
                Assert.All(guides, b => Assert.False(b.IsChecked));

                // Reload recreates item containers and puts connected devices first.
                guides[1].IsChecked = true;
                arrows[0].IsChecked = false;
                page.DataContext = new { HasDevices = true, DiscoveredDevices = devices.Reverse().ToArray() };
                page.UpdateLayout();
                var refreshed = Descendants(page).OfType<ToggleButton>().ToList();
                foreach (var device in devices)
                {
                    bool? Checked(string name) => refreshed.Single(
                        b => b.Name == name && b.DataContext == device).IsChecked;
                    Assert.Equal(device == devices[1], Checked("DeviceToggle"));
                    Assert.Equal(device == devices[0], Checked("SpecificationsToggle"));
                    Assert.Equal(device == devices[1], Checked("GuideToggle"));
                }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void EveryKnownRemoteModelHasExplicitVoiceTriggerOrModeSelector()
    {
        string unknownText = AppLocalization.Get("Devices_VoiceUnknown");
        foreach (var model in Enum.GetValues<RemoteModelType>())
        {
            if (model == RemoteModelType.Unknown) continue;
            var device = new RemoteDevice { ModelType = model };
            if (device.SupportsVoiceButtonMode)
            {
                Assert.Equal(string.Empty, device.FixedVoiceTrigger);
            }
            else
            {
                Assert.False(string.IsNullOrWhiteSpace(device.FixedVoiceTrigger));
                Assert.NotEqual(unknownText, device.FixedVoiceTrigger);
            }
        }
    }

    [Fact]
    public void VoiceModeCardGroupsSecondaryActionsIntoOverflowMenuAndSupportsRename()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-voice-mode-card-{Guid.NewGuid():N}.json");
        try
        {
            foreach (var key in new[] { "VoiceMode_Rename", "VoiceMode_Actions", "VoiceMode_Edit", "VoiceMode_Activate" })
            {
                string en = AppLocalization.GetForLanguage("en-US", key);
                string zh = AppLocalization.GetForLanguage("zh-CN", key);
                Assert.NotEqual(key, en);
                Assert.NotEqual(key, zh);
                Assert.NotEqual(en, zh);
            }

            var config = new ConfigService(path);
            Assert.True(config.TrySaveOnboarding(
                new InputToolConfig { Tool = TargetInputTool.WeChatInput, TriggerMode = VoiceTriggerMode.HoldToTalk, Shortcut = "Ctrl+Shift+R" },
                null, null, out _, voiceModeIndex: 0));
            Assert.True(config.TrySaveOnboarding(
                new InputToolConfig { Tool = TargetInputTool.DoubaoInput, TriggerMode = VoiceTriggerMode.HoldToTalk, Shortcut = "Ctrl+Shift+V" },
                null, null, out _, voiceModeIndex: 1));

            bool busy = false;
            using var vm = new IntegrationsViewModel(config, isVoiceBusy: () => busy);
            string defaultName = VoiceInputMode.DefaultName(TargetInputTool.DoubaoInput, "Ctrl+Shift+V");

            Assert.True(vm.RenameMode(1, "  豆包翻译  "));
            Assert.Equal("豆包翻译", vm.VoiceModes[1].CustomName);
            Assert.Equal("豆包翻译", vm.VoiceModes[1].DisplayName);
            Assert.Equal("豆包翻译", new ConfigService(path).Current.VoiceInputModes.Entries[1].Name);

            Assert.True(vm.RenameMode(1, "   "));
            Assert.Equal(string.Empty, vm.VoiceModes[1].CustomName);
            Assert.Equal(defaultName, vm.VoiceModes[1].DisplayName);

            Assert.True(vm.RenameMode(1, defaultName));
            Assert.Equal(string.Empty, vm.VoiceModes[1].CustomName);

            Assert.False(vm.RenameMode(-1, "Invalid"));
            Assert.False(vm.RenameMode(99, "Invalid"));

            busy = true;
            Assert.False(vm.RenameMode(1, "Blocked"));
            busy = false;

            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var resources = new ResourceDictionary
                    {
                        ["HeaderLinkButtonStyle"] = new Style(typeof(Button)),
                        ["BoolToVisibilityConverter"] = new BoolToVisibilityConverter()
                    };
                    var page = new IntegrationsPage(resources) { DataContext = vm };
                    page.Measure(new Size(680, 820));
                    page.Arrange(new Rect(0, 0, 680, 820));
                    page.UpdateLayout();

                    var buttons = Descendants(page).OfType<Button>().ToList();
                    Assert.DoesNotContain(buttons, b => Equals(b.Content, AppLocalization.Get("VoiceMode_Edit")));
                    Assert.DoesNotContain(buttons, b => Equals(b.Content, "🗑"));

                    var activateButtons = buttons.Where(b => AutomationProperties.GetAutomationId(b).StartsWith("integration.activate-mode.")).ToList();
                    Assert.Equal(2, activateButtons.Count);
                    Assert.Equal(Visibility.Collapsed, activateButtons[0].Visibility);
                    Assert.Equal(Visibility.Visible, activateButtons[1].Visibility);

                    static void InspectMenu(Button menuButton, Action<ContextMenu> assertMenu)
                    {
                        var menu = Assert.IsType<ContextMenu>(menuButton.ContextMenu);
                        menu.PlacementTarget = menuButton;
                        menu.IsOpen = true;
                        try
                        {
                            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                            menu.UpdateLayout();
                            assertMenu(menu);
                        }
                        finally
                        {
                            menu.IsOpen = false;
                        }
                    }

                    var menuButtons = buttons.Where(b => AutomationProperties.GetAutomationId(b).StartsWith("integration.mode-actions.")).ToList();
                    Assert.Equal(2, menuButtons.Count);
                    foreach (var menuButton in menuButtons)
                    {
                        InspectMenu(menuButton, menu =>
                        {
                            Assert.Same(menuButton.DataContext, menu.DataContext);
                            Assert.Equal(4, menu.Items.Count);
                            Assert.IsType<MenuItem>(menu.Items[0]);
                            Assert.IsType<MenuItem>(menu.Items[1]);
                            var sep = Assert.IsType<Separator>(menu.Items[2]);
                            var deleteItem = Assert.IsType<MenuItem>(menu.Items[3]);
                            Assert.Equal(Visibility.Visible, sep.Visibility);
                            Assert.Equal(Visibility.Visible, deleteItem.Visibility);
                        });
                    }

                    // Single remaining mode remains deletable and keeps Delete and its Separator visible.
                    Assert.True(config.TryRemoveVoiceInputMode(1, out _, out _));
                    vm.Reload();
                    page.UpdateLayout();
                    var singleMenuButton = Assert.Single(
                        Descendants(page).OfType<Button>(),
                        b => AutomationProperties.GetAutomationId(b) == "integration.mode-actions.0");
                    InspectMenu(singleMenuButton, singleMenu =>
                    {
                        Assert.Same(singleMenuButton.DataContext, singleMenu.DataContext);
                        Assert.True(Assert.IsType<VoiceInputModeCardViewModel>(singleMenu.DataContext).CanDelete);
                        Assert.Equal(Visibility.Visible, Assert.IsType<Separator>(singleMenu.Items[2]).Visibility);
                        Assert.Equal(Visibility.Visible, Assert.IsType<MenuItem>(singleMenu.Items[3]).Visibility);
                    });
                }
                catch (Exception ex) { failure = ex; }
                finally
                {
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.Null(failure);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
