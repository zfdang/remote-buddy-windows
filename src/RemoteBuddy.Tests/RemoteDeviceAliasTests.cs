// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public class RemoteDeviceAliasTests : IDisposable
{
    private readonly string _tempDir;

    public RemoteDeviceAliasTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"rb_alias_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        AppLocalization.SetLanguage(AppLocalization.ChineseCode);
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    internal sealed class AliasTestBluetoothManager : IBluetoothManager
    {
        public bool IsScanning { get; private set; }
        public bool IsConnected { get; set; }
        public bool IsReady { get; set; }
        public bool IsStreaming => false;
        public bool ConnectResult { get; set; } = true;
        public float CurrentGain { get; set; } = RemoteDevice.DefaultMicrophoneGain;
        public BluetoothSessionState SessionState => BluetoothSessionState.Idle;
        public string ConnectedDeviceName { get; set; } = string.Empty;
        public ulong ConnectedDeviceAddress { get; set; }
        public IReadOnlyCollection<ulong> ConnectedDeviceAddresses =>
            IsConnected && ConnectedDeviceAddress != 0 ? [ConnectedDeviceAddress] : [];
        public Guid? ConnectedDeviceContainerId => null;
        public RemoteDeviceInformation? ConnectedDeviceInformation => null;
        public G9N9NVoiceButtonMode VoiceButtonMode { get; set; } = G9N9NVoiceButtonMode.SmartToggle;

        public event Action<RemoteDevice>? DeviceDiscovered;
        public event Action<ulong, bool, string>? ConnectionStatusChanged;
        public event Action<ulong>? ConnectedDeviceInformationChanged;
        public event Action<ulong>? BatteryLevelChanged;
        public event Action<ulong, float>? AudioLevelChanged;
        public event Action<ulong>? VoiceButtonPressed;
        public event Action<ulong>? VoiceSessionStarted;
        public event Action<ulong>? VoiceSessionEnded;

        public void RaiseDeviceDiscovered(RemoteDevice device) => DeviceDiscovered?.Invoke(device);

        public void RaiseConnectionStatusChanged(ulong address, bool connected, string name) =>
            ConnectionStatusChanged?.Invoke(address, connected, name);

        public bool IsDeviceReady(ulong bluetoothAddress) =>
            IsReady && (ConnectedDeviceAddress == 0 || ConnectedDeviceAddress == bluetoothAddress);

        public void StartScanning() => IsScanning = true;
        public void StopScanning() => IsScanning = false;
        public void StartScan() => StartScanning();
        public void StopScan() => StopScanning();
        public Task DiscoverPairedRemotesAsync() => Task.CompletedTask;
        public Task<bool> ConnectAsync(ulong bluetoothAddress)
        {
            if (!ConnectResult)
            {
                IsConnected = false;
                IsReady = false;
                return Task.FromResult(false);
            }

            IsConnected = true;
            IsReady = true;
            ConnectedDeviceAddress = bluetoothAddress;
            return Task.FromResult(true);
        }
        public void Disconnect()
        {
            IsConnected = false;
            IsReady = false;
            ConnectedDeviceAddress = 0;
        }
        public Task<bool> StartVoiceSessionAsync() => Task.FromResult(true);
        public Task<bool> StopVoiceSessionAsync() => Task.FromResult(true);
        public void Dispose() { }

        public void TriggerUnusedEventsForCoverage()
        {
            ConnectedDeviceInformationChanged?.Invoke(0);
            BatteryLevelChanged?.Invoke(0);
            AudioLevelChanged?.Invoke(0, 0f);
            VoiceButtonPressed?.Invoke(0);
            VoiceSessionStarted?.Invoke(0);
            VoiceSessionEnded?.Invoke(0);
        }
    }

    [Fact]
    public void NormalizeAlias_TrimsCollapsesWhitespaceAndClampsGraphemes()
    {
        Assert.Null(RemoteDeviceNamePolicy.NormalizeAlias(null));
        Assert.Null(RemoteDeviceNamePolicy.NormalizeAlias("   \t\r\n  "));
        Assert.Equal("书房 遥控器", RemoteDeviceNamePolicy.NormalizeAlias("  书房\t遥控器\n "));
        Assert.Equal(6, RemoteDeviceNamePolicy.GetAliasCharacterCount("  书房\t遥控器\n "));

        string overlong = new('A', RemoteDeviceNamePolicy.MaximumAliasLength + 12);
        Assert.Equal(RemoteDeviceNamePolicy.MaximumAliasLength + 12, RemoteDeviceNamePolicy.GetAliasCharacterCount(overlong));
        string? normalized = RemoteDeviceNamePolicy.NormalizeAlias(overlong);
        Assert.NotNull(normalized);
        Assert.Equal(RemoteDeviceNamePolicy.MaximumAliasLength, RemoteDeviceNamePolicy.GetAliasCharacterCount(normalized));

        string emojiSequence = string.Concat(Enumerable.Repeat("🏠", RemoteDeviceNamePolicy.MaximumAliasLength + 3));
        string? clampedEmoji = RemoteDeviceNamePolicy.NormalizeAlias(emojiSequence);
        Assert.NotNull(clampedEmoji);
        Assert.Equal(RemoteDeviceNamePolicy.MaximumAliasLength, RemoteDeviceNamePolicy.GetAliasCharacterCount(clampedEmoji));
    }

    [Fact]
    public void NormalizeAlias_StripsControlAndZeroWidthCharacters_AndCountsComplexGraphemes()
    {
        Assert.Null(RemoteDeviceNamePolicy.NormalizeAlias("\u0001\u001F\u007F\u009F"));
        Assert.Null(RemoteDeviceNamePolicy.NormalizeAlias("\uFEFF\u200B\u200C\u2060\u200E\u202A\u2066"));
        Assert.Null(RemoteDeviceNamePolicy.NormalizeAlias("\u200D\uFE0F"));

        var controlDevice = new RemoteDevice
        {
            Name = "Chromecast Remote",
            CustomName = "\u0001\u200B\uFEFF",
            ModelType = RemoteModelType.GoogleG9N9N
        };
        Assert.False(controlDevice.HasCustomName);
        Assert.Equal("Chromecast Remote", controlDevice.DisplayName);

        Assert.Equal("客厅 遥控器", RemoteDeviceNamePolicy.NormalizeAlias("\uFEFF客厅\u0001\u200B 遥控器\u007F"));

        Assert.Equal(1, RemoteDeviceNamePolicy.GetAliasCharacterCount("e\u0301"));
        Assert.Equal(1, RemoteDeviceNamePolicy.GetAliasCharacterCount("🇨🇳"));
        Assert.Equal(1, RemoteDeviceNamePolicy.GetAliasCharacterCount("👨‍👩‍👧‍👦"));

        string zwjSequence = string.Concat(Enumerable.Repeat("👨‍👩‍👧‍👦", RemoteDeviceNamePolicy.MaximumAliasLength + 2));
        Assert.Equal(RemoteDeviceNamePolicy.MaximumAliasLength + 2, RemoteDeviceNamePolicy.GetAliasCharacterCount(zwjSequence));
        string? clampedZwj = RemoteDeviceNamePolicy.NormalizeAlias(zwjSequence);
        Assert.NotNull(clampedZwj);
        Assert.Equal(RemoteDeviceNamePolicy.MaximumAliasLength, RemoteDeviceNamePolicy.GetAliasCharacterCount(clampedZwj));
    }

    [Fact]
    public void CustomName_PersistsRestoresAndSurvivesBluetoothSystemNameRefresh()
    {
        string configPath = Path.Combine(_tempDir, "config.json");
        var config = new ConfigService(configPath);
        var device = new RemoteDevice
        {
            Id = "G9_1",
            BluetoothAddress = 0x112233445566,
            Name = "Chromecast Remote",
            ModelType = RemoteModelType.GoogleG9N9N
        };
        config.UpsertDevice(device);

        Assert.False(device.HasCustomName);
        Assert.Equal("Chromecast Remote", device.DefaultDisplayName);
        Assert.Equal("Chromecast Remote", device.DisplayName);
        Assert.Equal(device.ModelDisplayName, device.CardSubtitle);

        // Setting custom alias normalizes whitespace and persists cleanly.
        Assert.True(config.UpdateDeviceCustomName("G9_1", "  书房\t遥控器\n "));
        Assert.False(config.UpdateDeviceCustomName("G9_1", "书房 遥控器"));
        Assert.False(config.UpdateDeviceCustomName("MISSING", "Office"));

        // Bluetooth system name updates via UpsertDevice must preserve CustomName.
        config.UpsertDevice(new RemoteDevice
        {
            BluetoothAddress = 0x112233445566,
            Name = "Living Room Remote",
            ModelType = RemoteModelType.GoogleG9N9N
        });

        var reloaded = new ConfigService(configPath);
        var reloadedDev = Assert.Single(reloaded.Current.Devices);
        Assert.Equal("书房 遥控器", reloadedDev.CustomName);
        Assert.Equal("Living Room Remote", reloadedDev.Name);
        Assert.True(reloadedDev.HasCustomName);
        Assert.Equal("书房 遥控器", reloadedDev.DisplayName);
        Assert.Equal("Living Room Remote", reloadedDev.DefaultDisplayName);
        Assert.Equal("Living Room Remote", reloadedDev.CardSubtitle);
        Assert.Contains("Living Room Remote", reloadedDev.CardSubtitleToolTip);

        // Clearing alias restores auto-resolved default display name.
        Assert.True(reloaded.UpdateDeviceCustomName("G9_1", "   "));
        Assert.False(reloaded.UpdateDeviceCustomName("G9_1", null));

        var cleared = new ConfigService(configPath);
        var clearedDev = Assert.Single(cleared.Current.Devices);
        Assert.Equal(string.Empty, clearedDev.CustomName);
        Assert.False(clearedDev.HasCustomName);
        Assert.Equal("Living Room Remote", clearedDev.DisplayName);
        Assert.Equal(clearedDev.ModelDisplayName, clearedDev.CardSubtitle);
    }

    [Fact]
    public void DevicesViewModel_AliasUpdateRefreshesSidebarGeneralAndMappingStability()
    {
        string configPath = Path.Combine(_tempDir, "config-vm.json");
        var config = new ConfigService(configPath);
        var devA = new RemoteDevice
        {
            Id = "DEV_A",
            BluetoothAddress = 0x100000000001,
            Name = "Xiaomi Remote",
            ModelType = RemoteModelType.XiaomiRC003
        };
        var devB = new RemoteDevice
        {
            Id = "DEV_B",
            BluetoothAddress = 0x100000000002,
            Name = "Xiaomi Remote",
            ModelType = RemoteModelType.XiaomiRC003
        };
        config.Current.Devices.AddRange([devA, devB]);
        config.Current.SelectedDeviceId = devA.Id;

        using var bt = new AliasTestBluetoothManager
        {
            IsConnected = true,
            IsReady = true,
            ConnectedDeviceAddress = devA.BluetoothAddress,
            ConnectedDeviceName = devA.Name
        };

        using var mainVm = new MainViewModel(config, bt);
        bt.RaiseConnectionStatusChanged(devA.BluetoothAddress, true, devA.Name);
        Assert.Equal("Xiaomi Remote", mainVm.ConnectedDeviceName);
        Assert.Contains("Xiaomi Remote", mainVm.GeneralVm.RemoteSummary);

        // Assigning alphabetically reversed aliases updates display names without reordering or switching selected mapping device.
        Assert.True(mainVm.DevicesVm.UpdateDeviceCustomName(devA, "Zebra Remote"));
        Assert.True(mainVm.DevicesVm.UpdateDeviceCustomName(devB, "Alpha Remote"));

        Assert.Equal("Zebra Remote", mainVm.ConnectedDeviceName);
        Assert.Contains("Zebra Remote", mainVm.GeneralVm.RemoteSummary);
        Assert.Same(devA, mainVm.MappingVm.SelectedDevice);
        Assert.Equal(["DEV_A", "DEV_B"], mainVm.MappingVm.Devices.Select(d => d.Id).ToArray());

        // Discovery updates system Name without clobbering user CustomName.
        bt.RaiseDeviceDiscovered(new RemoteDevice
        {
            Id = "DEV_A",
            BluetoothAddress = devA.BluetoothAddress,
            Name = "Xiaomi Remote 2 Pro",
            ModelType = RemoteModelType.XiaomiRC003
        });
        Assert.Equal("Xiaomi Remote 2 Pro", devA.Name);
        Assert.Equal("Zebra Remote", devA.CustomName);
        Assert.Equal("Zebra Remote", devA.DisplayName);
    }

    [Fact]
    public void PrioritizeConnected_OrdersConnectedRemotesFirst_PreservingRelativeOrderAndMappingSelection()
    {
        string configPath = Path.Combine(_tempDir, "config-sort.json");
        var config = new ConfigService(configPath);
        var devA = new RemoteDevice
        {
            Id = "DEV_A",
            BluetoothAddress = 0x200000000001,
            Name = "Remote A",
            ModelType = RemoteModelType.XiaomiRC003
        };
        var devB = new RemoteDevice
        {
            Id = "DEV_B",
            BluetoothAddress = 0x200000000002,
            Name = "Remote B",
            ModelType = RemoteModelType.GoogleG9N9N
        };
        var devC = new RemoteDevice
        {
            Id = "DEV_C",
            BluetoothAddress = 0x200000000003,
            Name = "Remote C",
            ModelType = RemoteModelType.T1Remote
        };
        config.Current.Devices.AddRange([devA, devB, devC]);
        config.Current.SelectedDeviceId = devA.Id;

        var policySorted = RemoteDeviceNamePolicy.PrioritizeConnected(
            [devA, devB, devC],
            d => d.Id == "DEV_C");
        Assert.Equal(["DEV_C", "DEV_A", "DEV_B"], policySorted.Select(d => d.Id).ToArray());

        using var bt = new AliasTestBluetoothManager
        {
            IsConnected = true,
            IsReady = true,
            ConnectedDeviceAddress = devB.BluetoothAddress,
            ConnectedDeviceName = devB.Name
        };

        using var mainVm = new MainViewModel(config, bt);
        Assert.Equal(["DEV_B", "DEV_A", "DEV_C"], mainVm.DevicesVm.DiscoveredDevices.Select(d => d.Id).ToArray());
        Assert.Equal(["DEV_B", "DEV_A", "DEV_C"], mainVm.MappingVm.Devices.Select(d => d.Id).ToArray());
        Assert.Same(devA, mainVm.MappingVm.SelectedDevice);

        // Switching connection to DEV_C moves DEV_C to the top.
        bt.ConnectedDeviceAddress = devC.BluetoothAddress;
        bt.ConnectedDeviceName = devC.Name;
        bt.RaiseConnectionStatusChanged(devC.BluetoothAddress, true, devC.Name);
        Assert.Equal(["DEV_C", "DEV_A", "DEV_B"], mainVm.DevicesVm.DiscoveredDevices.Select(d => d.Id).ToArray());
        Assert.Equal(["DEV_C", "DEV_A", "DEV_B"], mainVm.MappingVm.Devices.Select(d => d.Id).ToArray());
        Assert.Same(devC, mainVm.MappingVm.SelectedDevice);

        // Disconnecting DEV_C restores original relative order.
        bt.IsConnected = false;
        bt.IsReady = false;
        bt.ConnectedDeviceAddress = 0;
        bt.RaiseConnectionStatusChanged(devC.BluetoothAddress, false, devC.Name);
        Assert.Equal(["DEV_A", "DEV_B", "DEV_C"], mainVm.DevicesVm.DiscoveredDevices.Select(d => d.Id).ToArray());
        Assert.Equal(["DEV_A", "DEV_B", "DEV_C"], mainVm.MappingVm.Devices.Select(d => d.Id).ToArray());

        // Direct DisconnectDevice via SortDiscoveredDevicesInPlace also restores canonical config order without Reload().
        bt.IsConnected = true;
        bt.IsReady = true;
        bt.ConnectedDeviceAddress = devB.BluetoothAddress;
        bt.ConnectedDeviceName = devB.Name;
        bt.RaiseConnectionStatusChanged(devB.BluetoothAddress, true, devB.Name);
        Assert.Equal(["DEV_B", "DEV_A", "DEV_C"], mainVm.DevicesVm.DiscoveredDevices.Select(d => d.Id).ToArray());

        bt.IsConnected = false;
        bt.IsReady = false;
        bt.ConnectedDeviceAddress = 0;
        mainVm.DevicesVm.DisconnectDevice(devB);
        Assert.Equal(["DEV_A", "DEV_B", "DEV_C"], mainVm.DevicesVm.DiscoveredDevices.Select(d => d.Id).ToArray());
    }

    [Fact]
    public void OnboardingViewModel_StagesAndPersistsCompletionAliasAtomically()
    {
        string configPath = Path.Combine(_tempDir, "config-onboarding.json");
        var config = new ConfigService(configPath);
        var existing = new RemoteDevice
        {
            Id = "DEV_1",
            BluetoothAddress = 0xAABBCCDDEEFF,
            Name = "Chromecast Remote",
            CustomName = "客厅",
            ModelType = RemoteModelType.GoogleG9N9N
        };
        config.Current.Devices.Add(existing);
        config.Current.SelectedDeviceId = existing.Id;
        Assert.True(config.Save());

        using var bt = new AliasTestBluetoothManager
        {
            IsConnected = true,
            IsReady = true,
            ConnectedDeviceAddress = existing.BluetoothAddress,
            ConnectedDeviceName = existing.Name
        };

        // 1. Editing alias in DeviceOnly wizard stages it without mutating saved config until Complete().
        using (var wizard = new OnboardingViewModel(config, bt, WizardMode.DeviceOnly))
        {
            var discovered = new RemoteDevice
            {
                Id = "DEV_1",
                BluetoothAddress = 0xAABBCCDDEEFF,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N
            };
            wizard.SelectedDevice = discovered;
            Assert.True(wizard.HasCompletionRemote);
            Assert.Equal("客厅", wizard.CompletionRemoteAlias);
            Assert.Equal("客厅", wizard.CompletionRemoteDisplayName);
            Assert.Equal("Chromecast Remote", wizard.CompletionRemoteDefaultName);

            Assert.True(wizard.UpdateSelectedDeviceAlias("  卧室\t遥控器  "));
            Assert.Equal("卧室 遥控器", wizard.CompletionRemoteDisplayName);
            Assert.Contains("卧室 遥控器", wizard.CompleteSummaryDescription);

            // Saved config remains unchanged prior to Complete().
            Assert.Equal("客厅", config.Current.Devices[0].CustomName);
        }

        Assert.Equal("客厅", new ConfigService(configPath).Current.Devices[0].CustomName);

        // 2. Completing wizard persists staged alias, including clearing back to default.
        using (var wizard = new OnboardingViewModel(config, bt, WizardMode.DeviceOnly))
        {
            var discovered = new RemoteDevice
            {
                Id = "DEV_1",
                BluetoothAddress = 0xAABBCCDDEEFF,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N
            };
            wizard.SelectedDevice = discovered;
            wizard.IsDeviceConnected = true;

            Assert.True(wizard.UpdateSelectedDeviceAlias("书房"));
            wizard.Complete();
            Assert.True(wizard.IsCompleted);
            Assert.Equal("书房", new ConfigService(configPath).Current.Devices[0].CustomName);
        }

        using (var wizard = new OnboardingViewModel(config, bt, WizardMode.DeviceOnly))
        {
            wizard.SelectedDevice = new RemoteDevice
            {
                Id = "DEV_1",
                BluetoothAddress = 0xAABBCCDDEEFF,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N
            };
            wizard.IsDeviceConnected = true;

            Assert.True(wizard.UpdateSelectedDeviceAlias(""));
            wizard.Complete();
            Assert.True(wizard.IsCompleted);
            Assert.Equal(string.Empty, new ConfigService(configPath).Current.Devices[0].CustomName);
        }

        // 3. Integration-only wizard has no completion remote summary card, but exposes voice mode naming.
        using var integrationWizard = new OnboardingViewModel(config, bt, WizardMode.Integration);
        Assert.False(integrationWizard.HasCompletionRemote);
        Assert.True(integrationWizard.HasCompletionVoiceMode);
        Assert.Equal(VoiceInputMode.DefaultName(integrationWizard.SelectedTool, integrationWizard.ShortcutText),
            integrationWizard.CompletionVoiceModeDisplayName);
        Assert.True(integrationWizard.UpdateVoiceModeName("  翻译  模式  "));
        Assert.Equal("翻译 模式", integrationWizard.CompletionVoiceModeDisplayName);
        Assert.True(integrationWizard.UpdateVoiceModeName(string.Empty));
        Assert.Equal(VoiceInputMode.DefaultName(integrationWizard.SelectedTool, integrationWizard.ShortcutText),
            integrationWizard.CompletionVoiceModeDisplayName);
    }

    [Fact]
    public async Task OnboardingViewModel_UpdatesConnectionStatusOnAliasEdit_AndLeavesDeviceUnmutatedOnSaveFailure()
    {
        string blockingFile = Path.Combine(_tempDir, "blocked-dir");
        File.WriteAllText(blockingFile, "blocks directory creation");
        string unwritablePath = Path.Combine(blockingFile, "config.json");
        var unwritableConfig = new ConfigService(unwritablePath);

        using var bt = new AliasTestBluetoothManager();
        var freshDevice = new RemoteDevice
        {
            Id = "NEW_DEV",
            BluetoothAddress = 0x554433221100,
            Name = "Chromecast Remote",
            ModelType = RemoteModelType.GoogleG9N9N
        };

        using var wizard = new OnboardingViewModel(unwritableConfig, bt, WizardMode.DeviceOnly);
        await wizard.ConnectDeviceAsync(freshDevice);
        Assert.Contains("Chromecast Remote", wizard.DeviceConnectionStatus);

        Assert.True(wizard.UpdateSelectedDeviceAlias("书房遥控器"));
        Assert.Contains("书房遥控器", wizard.DeviceConnectionStatus);

        wizard.Complete();
        Assert.False(wizard.IsCompleted);
        Assert.Equal(string.Empty, freshDevice.CustomName);
        Assert.Empty(unwritableConfig.Current.Devices);
    }

    [Fact]
    public void AliasLocalizationKeys_ResolveDistinctlyInBothLanguages()
    {
        string[] keys =
        [
            "Onboarding_Summary_Remote",
            "RemoteAlias_FieldTitle",
            "RemoteAlias_Edit",
            "RemoteAlias_EditForDevice",
            "RemoteAlias_DialogTitle",
            "RemoteAlias_DialogDetail",
            "RemoteAlias_Placeholder",
            "RemoteAlias_RestoreDefault",
            "RemoteAlias_TooLong"
        ];

        foreach (string key in keys)
        {
            AppLocalization.SetLanguage(AppLocalization.EnglishCode);
            string en = AppLocalization.Get(key);

            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
            string zh = AppLocalization.Get(key);

            Assert.NotEqual(key, en);
            Assert.NotEqual(key, zh);
            Assert.NotEqual(en, zh);
        }
    }
}

[Collection("AppLogger")]
public class RemoteDeviceAliasLoggingTests : IDisposable
{
    private readonly string _tempDir;

    public RemoteDeviceAliasLoggingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"rb_alias_log_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        AppLogger.ResetForTesting();
        AppLogger.Initialize(_tempDir);
    }

    public void Dispose()
    {
        AppLogger.ResetForTesting();
        AppLocalization.SetLanguage(AppLocalization.ChineseCode);
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task ConnectionFailureAndGateLogs_PreserveBluetoothIdentity_WithoutLoggingCustomAlias()
    {
        string configPath = Path.Combine(_tempDir, "config-logs.json");
        var config = new ConfigService(configPath);
        var device = new RemoteDevice
        {
            Id = "G9_LOG",
            BluetoothAddress = 0x112233445566,
            Name = "Chromecast Remote",
            CustomName = "Private Desk Alias",
            ModelType = RemoteModelType.GoogleG9N9N
        };
        config.Current.Devices.Add(device);
        config.Current.SelectedDeviceId = device.Id;
        Assert.True(config.Save());

        using var bt = new RemoteDeviceAliasTests.AliasTestBluetoothManager
        {
            ConnectResult = false
        };

        using var wizard = new OnboardingViewModel(config, bt, WizardMode.DeviceOnly)
        {
            CurrentStep = 1
        };
        await wizard.ConnectDeviceAsync(device);
        Assert.Contains("Private Desk Alias", wizard.ValidationError);
        Assert.Contains("Private Desk Alias", wizard.DeviceConnectionStatus);

        wizard.NextStep();

        using var devicesVm = new DevicesViewModel(config, bt);
        await devicesVm.ConnectDeviceAsync(device);
        Assert.Contains("Private Desk Alias", devicesVm.ConnectionFeedbackMessage);

        string logText = File.ReadAllText(AppLogger.CurrentLogFilePath);
        Assert.DoesNotContain("Private Desk Alias", logText);
        Assert.Contains("Chromecast Remote", logText);
        Assert.Contains("0x112233445566", logText);

        using var mainVm = new MainViewModel(config, bt);
        string clipboardText = mainVm.BuildDiagnosticSnapshot().BuildClipboardText();
        Assert.DoesNotContain("Private Desk Alias", clipboardText);
        Assert.Contains("Chromecast Remote", clipboardText);
        Assert.Contains("0x112233445566", clipboardText);
    }

    [Fact]
    public async Task RotatedLogsAndClipboardExport_ExcludeCustomAliasAfterRotation()
    {
        AppLogger.ResetForTesting();
        AppLogger.Initialize(_tempDir, maxSizeBytes: 1200, maxArchives: 2);

        string configPath = Path.Combine(_tempDir, "config-rotated-logs.json");
        var config = new ConfigService(configPath);
        var device = new RemoteDevice
        {
            Id = "G9_ROT",
            BluetoothAddress = 0x112233445566,
            Name = "Chromecast Remote",
            CustomName = "Private Desk Alias",
            ModelType = RemoteModelType.GoogleG9N9N
        };
        config.Current.Devices.Add(device);
        config.Current.SelectedDeviceId = device.Id;
        Assert.True(config.Save());

        using var bt = new RemoteDeviceAliasTests.AliasTestBluetoothManager
        {
            ConnectResult = false
        };

        using var mainVm = new MainViewModel(config, bt);
        for (int i = 0; i < 20; i++)
        {
            await mainVm.DevicesVm.ConnectDeviceAsync(device);
            config.UpdateDeviceCustomName(device.Id, i % 2 == 0 ? "Secret Bedroom Alias" : "Private Desk Alias");
        }

        string archivePath = Path.Combine(_tempDir, "app.1.log");
        Assert.True(File.Exists(archivePath));

        foreach (string file in Directory.GetFiles(_tempDir, "app*.log"))
        {
            string content = File.ReadAllText(file);
            Assert.DoesNotContain("Private Desk Alias", content);
            Assert.DoesNotContain("Secret Bedroom Alias", content);
        }

        string clipboardText = mainVm.BuildDiagnosticSnapshot().BuildClipboardText();
        Assert.DoesNotContain("Private Desk Alias", clipboardText);
        Assert.DoesNotContain("Secret Bedroom Alias", clipboardText);
        Assert.Contains("Chromecast Remote", clipboardText);
        Assert.Contains("0x112233445566", clipboardText);
    }
}
