// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

[Collection("AppLocalization")]
public class GeneralAppTipsTests
{
    private sealed class StubBluetoothManager : IBluetoothManager
    {
        public bool IsScanning => false;
        public bool IsConnected => false;
        public bool IsReady => false;
        public bool IsStreaming => false;
        public float CurrentGain { get; set; } = RemoteDevice.DefaultMicrophoneGain;
        public BluetoothSessionState SessionState => BluetoothSessionState.Idle;
        public string ConnectedDeviceName => string.Empty;
        public ulong ConnectedDeviceAddress => 0;
        public Guid? ConnectedDeviceContainerId => null;
        public RemoteDeviceInformation? ConnectedDeviceInformation => null;
        public G9N9NVoiceButtonMode VoiceButtonMode { get; set; } = G9N9NVoiceButtonMode.SmartToggle;

#pragma warning disable CS0067
        public event Action<RemoteDevice>? DeviceDiscovered;
        public event Action<ulong, bool, string>? ConnectionStatusChanged;
        public event Action<ulong>? ConnectedDeviceInformationChanged;
        public event Action<ulong, float>? AudioLevelChanged;
        public event Action<ulong>? VoiceButtonPressed;
        public event Action<ulong>? VoiceSessionStarted;
        public event Action<ulong>? VoiceSessionEnded;
#pragma warning restore CS0067

        public void StartScanning() { }
        public void StopScanning() { }
        public Task DiscoverPairedRemotesAsync() => Task.CompletedTask;
        public void StartScan() { }
        public void StopScan() { }
        public Task<bool> ConnectAsync(ulong bluetoothAddress) => Task.FromResult(false);
        public void Disconnect() { }
        public Task<bool> StartVoiceSessionAsync() => Task.FromResult(false);
        public Task<bool> StopVoiceSessionAsync() => Task.FromResult(false);
        public void Dispose() { }
    }

    [Fact]
    public void Catalog_HasExpectedCountUniqueIdsAndLocalizedCopy()
    {
        var tips = GeneralAppTips.All;
        Assert.Equal(15, tips.Count);
        Assert.Equal(tips.Count, tips.Select(t => t.Id).Distinct(StringComparer.Ordinal).Count());

        var zh = AppLocalization.GetTable(AppLocalization.ChineseCode);
        var en = AppLocalization.GetTable(AppLocalization.EnglishCode);

        string[] commonKeys =
        [
            "General_Tips_Title",
            "General_Tips_Previous",
            "General_Tips_Next",
            "General_Tips_LearnMore"
        ];

        foreach (string key in commonKeys)
        {
            Assert.False(string.IsNullOrWhiteSpace(zh[key]), $"Missing zh-CN value for {key}");
            Assert.False(string.IsNullOrWhiteSpace(en[key]), $"Missing en-US value for {key}");
        }

        foreach (var tip in tips)
        {
            Assert.False(string.IsNullOrWhiteSpace(tip.FaqAnchor));
            Assert.False(string.IsNullOrWhiteSpace(zh[tip.TitleKey]), $"Missing zh-CN title for {tip.Id}");
            Assert.False(string.IsNullOrWhiteSpace(zh[tip.SummaryKey]), $"Missing zh-CN summary for {tip.Id}");
            Assert.False(string.IsNullOrWhiteSpace(en[tip.TitleKey]), $"Missing en-US title for {tip.Id}");
            Assert.False(string.IsNullOrWhiteSpace(en[tip.SummaryKey]), $"Missing en-US summary for {tip.Id}");
        }
    }

    [Fact]
    public void Rotation_AdvancesWrapsAndManualSteppingUpdatesNextVisit()
    {
        int count = GeneralAppTips.All.Count;
        Assert.Equal(0, GeneralAppTipRotation.NormalizeIndex(-count, count));
        Assert.Equal(count - 1, GeneralAppTipRotation.NormalizeIndex(-1, count));

        var (first, nextAfterFirst) = GeneralAppTipRotation.SelectForVisit(0, count);
        Assert.Equal(0, first);
        Assert.Equal(1, nextAfterFirst);

        var (last, wrappedNext) = GeneralAppTipRotation.SelectForVisit(count - 1, count);
        Assert.Equal(count - 1, last);
        Assert.Equal(0, wrappedNext);

        var (steppedBack, nextAfterBack) = GeneralAppTipRotation.Step(0, -1, count);
        Assert.Equal(count - 1, steppedBack);
        Assert.Equal(0, nextAfterBack);

        var (steppedForward, nextAfterForward) = GeneralAppTipRotation.Step(count - 1, 1, count);
        Assert.Equal(0, steppedForward);
        Assert.Equal(1, nextAfterForward);
    }

    [Fact]
    public void GeneralViewModel_OnPageOpened_RotatesAndPersistsAcrossInstances()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"rb_tips_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string configPath = Path.Combine(tempDir, "config.json");

        try
        {
            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
            var config = new ConfigService(configPath);
            using var bt = new StubBluetoothManager();
            using var vm1 = new GeneralViewModel(config, bt, () => { }, _ => { });

            Assert.Equal(0, vm1.CurrentTipIndex);
            Assert.Equal(0, config.Current.NextGeneralTipIndex);

            vm1.OnPageOpened();
            Assert.Equal(0, vm1.CurrentTipIndex);
            Assert.Equal($"1/{GeneralAppTips.All.Count}", vm1.TipCounterText);
            Assert.Equal(1, config.Current.NextGeneralTipIndex);

            var reloadedConfig = new ConfigService(configPath);
            Assert.Equal(1, reloadedConfig.Current.NextGeneralTipIndex);
            using var vm2 = new GeneralViewModel(reloadedConfig, bt, () => { }, _ => { });
            vm2.OnPageOpened();
            Assert.Equal(1, vm2.CurrentTipIndex);
            Assert.Equal(2, reloadedConfig.Current.NextGeneralTipIndex);

            vm2.PreviousTip();
            Assert.Equal(0, vm2.CurrentTipIndex);
            vm2.PreviousTip();
            Assert.Equal(GeneralAppTips.All.Count - 1, vm2.CurrentTipIndex);
            vm2.NextTip();
            Assert.Equal(0, vm2.CurrentTipIndex);
            Assert.Equal(1, reloadedConfig.Current.NextGeneralTipIndex);

            string? openedUrl = null;
            vm2.OpenUrlAction = url => openedUrl = url;
            string zhExpectedTitle = vm2.CurrentTipTitle;
            Assert.Equal($"https://remote.zfdang.com/faq.html#{vm2.CurrentTip.FaqAnchor}", vm2.CurrentTipFaqUrl);
            vm2.OpenCurrentTipFaq();
            Assert.Equal(vm2.CurrentTipFaqUrl, openedUrl);

            AppLocalization.SetLanguage(AppLocalization.EnglishCode);
            vm2.RefreshLocalization();
            Assert.NotEqual(zhExpectedTitle, vm2.CurrentTipTitle);
            Assert.Equal($"https://remote.zfdang.com/faq_en.html#{vm2.CurrentTip.FaqAnchor}", vm2.CurrentTipFaqUrl);
        }
        finally
        {
            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }
}
