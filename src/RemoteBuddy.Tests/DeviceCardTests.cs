// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using RemoteBuddy.App.Converters;
using RemoteBuddy.App.Views.Pages;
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
