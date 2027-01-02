// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Protocols;
using RemoteBuddy.Platform.Windows.Audio;
using RemoteBuddy.Platform.Windows.Bluetooth;
using RemoteBuddy.Platform.Windows.Input;
using Xunit;

namespace RemoteBuddy.Tests;

public class OnboardingConnectionTests
{
    [Theory]
    [InlineData(false, WizardMode.Full, WizardMode.Full)]
    [InlineData(false, WizardMode.DeviceOnly, WizardMode.DeviceOnly)]
    [InlineData(false, WizardMode.Integration, WizardMode.Integration)]
    [InlineData(false, null, null)]
    [InlineData(true, null, WizardMode.Full)]
    [InlineData(true, WizardMode.Full, WizardMode.Full)]
    public void StartupResumesTheDraftWizardEvenAfterInitialSetup(bool needsInitialSetup, WizardMode? mode, WizardMode? expected)
    {
        Assert.Equal(expected, RemoteBuddy.App.App.GetStartupWizardMode(needsInitialSetup, mode));
    }

    [Fact]
    public void ElevationRelaunchResumesTranscriptionWithTheUnsavedInputTool()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-elevation-{Guid.NewGuid():N}.json");
        Guid id = Guid.NewGuid();
        var draft = new OnboardingElevationDraft(WizardMode.Integration, WizardStep.TranscriptionVerify, TargetInputTool.Chatterfly,
            VoiceTriggerMode.HoldToTalk, "Ctrl+Shift+B", null, VoiceModeIndex: 1, VoiceModeName: "指令模式");
        try
        {
            Assert.True(draft.TrySave(path, id));
            var restored = Assert.IsType<OnboardingElevationDraft>(OnboardingElevationDraft.Consume(path, id));
            Assert.Equal(draft, restored);
            Assert.Null(OnboardingElevationDraft.Consume(path, id));

            var config = new ConfigService(path);
            using var manager = new WinRtBluetoothManager();
            using var wizard = new OnboardingViewModel(config, manager, restored.Mode);
            wizard.ResumeAfterElevation(restored);

            Assert.Equal(WizardStep.TranscriptionVerify, wizard.CurrentWizardStep);
            Assert.Equal(TargetInputTool.Chatterfly, wizard.SelectedTool);
            Assert.Equal("Ctrl+Shift+B", wizard.ShortcutText);
            Assert.Equal(1, wizard.TargetVoiceModeIndex);
            Assert.Equal("指令模式", wizard.CompletionVoiceModeAlias);
            Assert.Equal(TargetInputTool.WeChatInput, config.Current.InputTool.Tool);
        }
        finally
        {
            OnboardingElevationDraft.Delete(path, id);
        }
    }

    [Theory]
    [InlineData(WizardMode.Full)]
    [InlineData(WizardMode.DeviceOnly)]
    public void ElevationRelaunchResumesButtonTestWithConnectedRemote(WizardMode mode)
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-elevation-btn-{Guid.NewGuid():N}.json");
        Guid id = Guid.NewGuid();
        Guid invalidId = Guid.NewGuid();
        var remote = new RemoteDevice
        {
            Id = "g9",
            Name = "Chromecast Remote",
            BluetoothAddress = 0x475451786A4B,
            ModelType = RemoteModelType.GoogleG9N9N
        };
        try
        {
            var config = new ConfigService(path);
            using var manager = new WinRtBluetoothManager();
            using var sourceWizard = new OnboardingViewModel(config, manager, mode)
            {
                SelectedDevice = remote,
                CurrentStep = mode == WizardMode.DeviceOnly ? 2 : 3
            };
            var draft = sourceWizard.CreateElevationDraft();
            Assert.Equal(WizardStep.ButtonTest, draft.Step);
            if (mode == WizardMode.DeviceOnly)
                Assert.Equal(string.Empty, draft.Shortcut);

            Assert.True(draft.TrySave(path, id));
            var restored = Assert.IsType<OnboardingElevationDraft>(OnboardingElevationDraft.Consume(path, id));
            Assert.Equal(WizardStep.ButtonTest, restored.Step);
            Assert.Equal(remote.BluetoothAddress, restored.Device?.BluetoothAddress);

            using var wizard = new OnboardingViewModel(config, manager, restored.Mode);
            wizard.ResumeAfterElevation(restored);

            Assert.Equal(WizardStep.ButtonTest, wizard.CurrentWizardStep);
            Assert.Equal(remote.BluetoothAddress, wizard.SelectedDevice?.BluetoothAddress);

            var missingDeviceDraft = draft with { Device = null };
            Assert.True(missingDeviceDraft.TrySave(path, invalidId));
            Assert.Null(OnboardingElevationDraft.Consume(path, invalidId));
        }
        finally
        {
            OnboardingElevationDraft.Delete(path, id);
            OnboardingElevationDraft.Delete(path, invalidId);
        }
    }

    [Fact]
    public void ButtonTest_ShowsAdminHintOnlyWhenNotAdministratorAndNotYetTested()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-btn-admin-{Guid.NewGuid():N}.json"));
        using var manager = new WinRtBluetoothManager();
        bool isAdmin = false;
        bool isSupportedHost = true;
        using var wizard = new OnboardingViewModel(config, manager, WizardMode.Full)
        {
            IsAdministratorCheck = () => isAdmin,
            IsWudfTapSupportedCheck = () => isSupportedHost
        };

        isAdmin = true;
        Assert.Contains(AppLocalization.Get("Onboarding_Step2_FridaUnknown"), wizard.DriverCheckFridaStatusText);
        isAdmin = false;

        // Not on ButtonTest yet -> hidden.
        Assert.False(wizard.ShowButtonTestAdminHint);

        // Move to ButtonTest step while non-admin and untested -> visible.
        wizard.CurrentStep = 3;
        Assert.Equal(WizardStep.ButtonTest, wizard.CurrentWizardStep);
        Assert.True(wizard.ShowButtonTestAdminHint);

        // Unsupported host (e.g. non-x64) -> hidden.
        isSupportedHost = false;
        wizard.NotifyAdminStatusChanged();
        Assert.False(wizard.ShowButtonTestAdminHint);
        isSupportedHost = true;

        // As admin -> hidden.
        isAdmin = true;
        wizard.NotifyAdminStatusChanged();
        Assert.False(wizard.ShowButtonTestAdminHint);

        // Back to non-admin, once a button is received -> hidden.
        isAdmin = false;
        wizard.NotifyAdminStatusChanged();
        Assert.True(wizard.ShowButtonTestAdminHint);

        wizard.SelectedDevice = new RemoteDevice { BluetoothAddress = 0x475451786A4B, Name = "Chromecast Remote" };
        wizard.IsDeviceConnected = true;
        wizard.NotifyButtonPressed(RemoteButton.Up, 0x475451786A4B);
        Assert.False(wizard.ShowButtonTestAdminHint);
    }

    [Theory]
    [InlineData("DoubaoInput")]
    [InlineData("Chatterfly")]
    [InlineData("WeChatInput")]
    public void IntegrationChecksNewToolPermissionsBeforeTranscription(string preset)
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-tool-permissions-{Guid.NewGuid():N}.json"));
        using var manager = new WinRtBluetoothManager();
        using var driver = new UsbKeyboardDriverViewModel(() => false, () => { });
        using var wizard = new OnboardingViewModel(config, manager, WizardMode.Integration)
        {
            UsbKeyboardDriver = driver
        };
        wizard.ApplyPreset(preset);
        wizard.NextStep();
        Assert.Equal(WizardStep.ImeConfig, wizard.CurrentWizardStep);
        Assert.Contains("权限与驱动", wizard.ValidationError);
    }

    [Fact]
    public void SkipSetupPersistsWithoutMarkingWizardVerified()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-skip-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            using var manager = new WinRtBluetoothManager();
            using var vm = new OnboardingViewModel(config, manager);
            bool closed = false;
            vm.RequestClose += () => closed = true;

            vm.SkipSetup();

            var saved = new ConfigService(path).Current;
            Assert.True(closed);
            Assert.True(saved.HasSkippedOnboarding);
            Assert.False(saved.NeedsInitialOnboarding);
            Assert.False(saved.HasCompletedOnboarding);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void IntegrationCompletion_WriteFailureKeepsDraftOpenAndCanRetry()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"vib-onboarding-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "config.json");
        File.WriteAllText(directory, "blocks creation of the config directory");
        try
        {
            var config = new ConfigService(path);
            using var manager = new WinRtBluetoothManager();
            using var vm = new OnboardingViewModel(config, manager, WizardMode.Integration);
            vm.ApplyPreset("Typeless");
            int closed = 0;
            vm.RequestClose += () => closed++;

            vm.Complete();

            Assert.False(vm.IsCompleted);
            Assert.Equal(0, closed);
            Assert.Equal(TargetInputTool.WeChatInput, config.Current.InputTool.Tool);
            Assert.Equal(TargetInputTool.Typeless, vm.SelectedTool);
            Assert.Contains("无法保存", vm.ValidationError);

            File.Delete(directory);
            vm.Complete();

            Assert.True(vm.IsCompleted);
            Assert.Equal(1, closed);
            Assert.Equal(TargetInputTool.Typeless, new ConfigService(path).Current.InputTool.Tool);
        }
        finally
        {
            if (File.Exists(directory)) File.Delete(directory);
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ctrl+Unknown")]
    public void ToolConfiguration_InvalidShortcut_DoesNotAdvanceOrOverwriteSavedShortcut(string shortcut)
    {
        using var manager = new WinRtBluetoothManager();
        var config = CreateConfig();
        using var vm = new OnboardingViewModel(config, manager)
        {
            CurrentStep = 5,
            ShortcutText = shortcut
        };

        vm.NextStep();

        Assert.Equal(5, vm.CurrentStep);
        Assert.Equal("Ctrl+F5", config.Current.InputTool.Shortcut);
        Assert.Contains("快捷键", vm.ValidationError);
        vm.ApplyPreset("WeChatInput");
        Assert.Equal("Ctrl+F5", vm.ShortcutText);
        vm.NextStep();
        Assert.Equal(6, vm.CurrentStep);
        Assert.Empty(vm.ValidationError);
    }

    [Fact]
    public void ReopeningWizard_WithReadyService_RestoresDeviceAndPassesConnectionStep()
    {
        using var manager = new FakeOnboardingBluetoothManager();
        manager.ReadyAddresses.Add(0x1234);
        var config = CreateConfig();
        using var vm = new OnboardingViewModel(config, manager) { CurrentStep = 2 };

        Assert.Same(config.Current.Devices[0], vm.SelectedDevice);
        Assert.Single(vm.DiscoveredDevices);
        Assert.True(vm.IsDeviceConnected);
        vm.NextStep();
        Assert.Equal(3, vm.CurrentStep);
        Assert.Empty(vm.ValidationError);
    }

    [Fact]
    public void DeviceOnlyWizard_ExistingRemoteReconnectWithoutSelection_DoesNotEnableProgressOrSave()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-w06-unselected-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Current.Devices.Add(new RemoteDevice { Id = "A", BluetoothAddress = 0xAAAA, Name = "Remote A" });
            using var bt = new FakeOnboardingBluetoothManager();
            using var vm = new OnboardingViewModel(config, bt, WizardMode.DeviceOnly);

            bt.ReadyAddresses.Add(0xAAAA);
            bt.RaiseConnectionChanged(0xAAAA, true, "Remote A");
            Assert.False(vm.IsDeviceConnected);

            vm.NextStep();
            Assert.Equal(WizardStep.DeviceConnect, vm.CurrentWizardStep);
            Assert.False(string.IsNullOrEmpty(vm.ValidationError));

            // Even if user jumps to AudioTest, audio from unrelated Remote A must not pass.
            vm.CurrentStep = 3;
            bt.RaiseAudioLevel(0xAAAA, 0.8f);
            Assert.False(vm.HasAudioTested);

            vm.CurrentStep = 4;
            vm.Complete();
            Assert.False(vm.IsCompleted);
            Assert.Single(config.Current.Devices);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void GoogleTVG10DistinguishesOfflineAndUnverifiedDevices()
    {
        var missing = new RemoteDeviceInformation(0x1234);
        var verified = missing with { PnpId = (0x0957, 0x0006) };
        var mismatch = missing with { PnpId = (0x0957, 0x0007) };
        Assert.Null(WinRtBluetoothManager.GoogleTVG10ConnectionError(verified, true));
        Assert.Equal("Platform_Ble_GoogleTVG10Disconnected", WinRtBluetoothManager.GoogleTVG10ConnectionError(verified, false));
        Assert.Equal("Platform_Ble_GoogleTVG10Disconnected", WinRtBluetoothManager.GoogleTVG10ConnectionError(missing, false));
        Assert.Equal("Platform_Ble_GoogleTVG10Identity", WinRtBluetoothManager.GoogleTVG10ConnectionError(missing, true));
        Assert.Equal("Platform_Ble_GoogleTVG10Identity", WinRtBluetoothManager.GoogleTVG10ConnectionError(mismatch, true));
    }

    [Theory]
    [InlineData(WizardMode.Full, 3, 7)]
    [InlineData(WizardMode.DeviceOnly, 2, 4)]
    public void GoogleTVG10KeepsAudioTestAndVoiceSetupSteps(
        WizardMode mode, int buttonStep, int standardCount)
    {
        using var bt = new FakeOnboardingBluetoothManager();
        using var vm = new OnboardingViewModel(CreateConfig(), bt, mode);
        vm.CurrentStep = standardCount;
        var g10 = new RemoteDevice { Name = "B21", ModelType = RemoteModelType.GoogleTVG10, VoiceButtonMode = G9N9NVoiceButtonMode.SmartToggle };
        vm.SelectedDevice = g10;
        Assert.Equal(mode == WizardMode.Full, vm.HasCompletionVoiceMode);
        Assert.Equal(standardCount, vm.TotalSteps);
        Assert.Equal(standardCount, vm.CurrentStep);
        Assert.Equal(RemoteBuddy.Core.Localization.AppLocalization.Get("Onboarding_Step7_PressCue_SmartToggle"),
            vm.AudioTestVoicePressHint);
        g10.VoiceButtonMode = G9N9NVoiceButtonMode.HoldToTalk;
        Assert.Equal(RemoteBuddy.Core.Localization.AppLocalization.Get("Onboarding_Step7_PressCue_Hold"),
            vm.AudioTestVoicePressHint);
        vm.CurrentStep = buttonStep;
        Assert.Equal(WizardStep.ButtonTest, vm.CurrentWizardStep);
        vm.CurrentStep++;
        Assert.Equal(WizardStep.AudioTest, vm.CurrentWizardStep);
        vm.CurrentStep++;
        Assert.Equal(mode == WizardMode.Full ? WizardStep.ImeConfig : WizardStep.Complete, vm.CurrentWizardStep);
    }

    [Fact]
    public void DeviceOnlyWizard_SelectedOfflineDevice_IgnoresOtherRemoteConnectionAndAudio()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-w06-offline-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var remoteA = new RemoteDevice { Id = "A", BluetoothAddress = 0xAAAA, Name = "Remote A" };
            var remoteB = new RemoteDevice { Id = "B", BluetoothAddress = 0xBBBB, Name = "Remote B" };
            config.Current.Devices.Add(remoteA);
            using var bt = new FakeOnboardingBluetoothManager();
            using var vm = new OnboardingViewModel(config, bt, WizardMode.DeviceOnly)
            {
                SelectedDevice = remoteB
            };

            bt.ReadyAddresses.Add(remoteA.BluetoothAddress);
            bt.RaiseConnectionChanged(remoteA.BluetoothAddress, true, remoteA.Name);
            Assert.False(vm.IsDeviceConnected);

            vm.NextStep();
            Assert.Equal(WizardStep.DeviceConnect, vm.CurrentWizardStep);

            vm.CurrentStep = 3;
            bt.RaiseAudioLevel(remoteA.BluetoothAddress, 0.8f);
            Assert.False(vm.HasAudioTested);

            // Once selected Remote B becomes ready and emits audio, it advances and persists once.
            vm.CurrentStep = 1;
            bt.ReadyAddresses.Add(remoteB.BluetoothAddress);
            bt.RaiseConnectionChanged(remoteB.BluetoothAddress, true, remoteB.Name);
            Assert.True(vm.IsDeviceConnected);
            vm.NextStep();
            Assert.Equal(WizardStep.ButtonTest, vm.CurrentWizardStep);
            vm.CurrentStep = 3;
            bt.RaiseAudioLevel(remoteB.BluetoothAddress, 0.8f);
            Assert.True(vm.HasAudioTested);
            vm.CurrentStep = 4;
            vm.Complete();
            Assert.True(vm.IsCompleted);
            Assert.Equal(2, new ConfigService(path).Current.Devices.Count);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void FullWizard_UnselectedOrOtherReadyDevice_DoesNotMarkConnected()
    {
        var config = CreateConfig();
        using var bt = new FakeOnboardingBluetoothManager();
        bt.ReadyAddresses.Add(0x5678); // Different from config's selected 0x1234.
        using var vm = new OnboardingViewModel(config, bt, WizardMode.Full);

        Assert.False(vm.IsDeviceConnected);
        vm.CurrentStep = 2;
        vm.NextStep();
        Assert.Equal(WizardStep.DeviceConnect, vm.CurrentWizardStep);
    }

    [Fact]
    public void IntegrationWizard_StillCompletesWithoutSelectedDevice()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-w06-int-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            using var bt = new FakeOnboardingBluetoothManager();
            using var vm = new OnboardingViewModel(config, bt, WizardMode.Integration);

            Assert.Null(vm.SelectedDevice);
            vm.Complete();
            Assert.True(vm.IsCompleted);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    private sealed class FakeOnboardingBluetoothManager : IBluetoothManager
    {
        public HashSet<ulong> ReadyAddresses { get; } = [];
        public Dictionary<ulong, RemoteDeviceInformation> DeviceInfoByAddress { get; } = [];
        public bool IsScanning => false;
        public bool IsConnected => ReadyAddresses.Count > 0;
        public bool IsReady => ReadyAddresses.Count > 0;
        public bool IsStreaming => false;
        public float CurrentGain { get; set; } = RemoteDevice.DefaultMicrophoneGain;
        public BluetoothSessionState SessionState => BluetoothSessionState.Idle;
        public string ConnectedDeviceName => string.Empty;
        public ulong ConnectedDeviceAddress => ReadyAddresses.FirstOrDefault();
        public Guid? ConnectedDeviceContainerId => null;
        public RemoteDeviceInformation? ConnectedDeviceInformation => null;
        public RemoteDeviceInformation? GetDeviceInformation(ulong address) =>
            DeviceInfoByAddress.TryGetValue(address, out var info) ? info : null;
        public G9N9NVoiceButtonMode VoiceButtonMode { get; set; } = G9N9NVoiceButtonMode.SmartToggle;
        public IReadOnlyCollection<ulong> ConnectedDeviceAddresses => ReadyAddresses.ToArray();
        public bool IsDeviceReady(ulong address) => address != 0 && ReadyAddresses.Contains(address);

#pragma warning disable CS0067
        public event Action<RemoteDevice>? DeviceDiscovered;
        public event Action<ulong, bool, string>? ConnectionStatusChanged;
        public event Action<ulong>? ConnectedDeviceInformationChanged;
        public event Action<ulong, float>? AudioLevelChanged;
        public event Action<ulong>? VoiceButtonPressed;
        public event Action<ulong>? VoiceSessionStarted;
        public event Action<ulong>? VoiceSessionEnded;
#pragma warning restore CS0067

        public void RaiseConnectionChanged(ulong address, bool connected, string name) =>
            ConnectionStatusChanged?.Invoke(address, connected, name);
        public void RaiseAudioLevel(ulong address, float level) => AudioLevelChanged?.Invoke(address, level);
        public void RaiseVoiceSessionEnded(ulong address) => VoiceSessionEnded?.Invoke(address);
        public void StartScanning() { }
        public void StopScanning() { }
        public Task DiscoverPairedRemotesAsync() => Task.CompletedTask;
        public void StartScan() { }
        public void StopScan() { }
        public Task<bool> ConnectAsync(ulong bluetoothAddress) => Task.FromResult(ReadyAddresses.Contains(bluetoothAddress));
        public void Disconnect() => ReadyAddresses.Clear();
        public Task<bool> StartVoiceSessionAsync() => Task.FromResult(false);
        public Task<bool> StopVoiceSessionAsync() => Task.FromResult(false);
        public void Dispose() { }
    }

    [Fact]
    public void SavedConnectedFlag_WithoutReadyService_DoesNotPassConnectionStep()
    {
        using var manager = new WinRtBluetoothManager();
        var vm = new OnboardingViewModel(CreateConfig(), manager) { CurrentStep = 2 };

        Assert.False(vm.IsDeviceConnected);
        vm.NextStep();
        Assert.Equal(2, vm.CurrentStep);
        Assert.Equal(AppLocalization.Get("Onboarding_Err_DeviceNotConnected"), vm.ValidationError);
    }

    [Fact]
    public void Disconnect_ClearsServiceReadiness()
    {
        using var manager = new WinRtBluetoothManager();
        typeof(WinRtBluetoothManager).GetProperty(nameof(WinRtBluetoothManager.IsReady))!
            .SetValue(manager, true);
        manager.Disconnect();
        Assert.False(manager.IsReady);
    }

    [Fact]
    public void ChromecastButtonTest_DistinguishesVoiceFromOrdinaryButtonActivity()
    {
        using var manager = new WinRtBluetoothManager();
        var config = CreateConfig();
        config.Current.Devices[0].ModelType = RemoteModelType.GoogleG9N9N;
        using var vm = new OnboardingViewModel(config, manager) { CurrentStep = 3, IsDeviceConnected = true };

        vm.NotifyButtonPressed(RemoteButton.Voice, 0x1234);
        Assert.Contains("已识别语音键", vm.LastPressedButtonName);
        Assert.False(vm.HasButtonTested);
        vm.NextStep();
        Assert.Equal(WizardStep.ButtonTest, vm.CurrentWizardStep);

        vm.NotifyTruncatedPacketDetected();
        Assert.False(vm.HasButtonTested);
        vm.NextStep();
        Assert.Equal(WizardStep.ButtonTest, vm.CurrentWizardStep);
        Assert.Equal("检测到普通按键活动", vm.LastPressedButtonName);
        Assert.Contains("未提供键码", vm.TruncationWarningMessage);

        vm.NotifyButtonPressed(RemoteButton.Voice, 0x1234);
        Assert.Contains("已识别语音键", vm.LastPressedButtonName);
        Assert.Contains("未提供键码", vm.TruncationWarningMessage);

        vm.NotifyButtonPressed(RemoteButton.Left, 0);
        vm.NotifyButtonPressed(RemoteButton.Left, 0x5678);
        Assert.False(vm.HasButtonTested);
        Assert.Contains("未提供键码", vm.TruncationWarningMessage);

        vm.NotifyButtonPressed(RemoteButton.Left, 0x1234);
        Assert.Contains("方向左键", vm.LastPressedButtonName);
        Assert.Empty(vm.TruncationWarningMessage);

        vm.NotifyButtonPressed(RemoteButton.Voice, 0x1234);
        Assert.Contains("方向左键", vm.LastPressedButtonName);
        Assert.True(vm.HasButtonTested);
        Assert.False(vm.SkipOrdinaryButtonTestCommand.CanExecute(null));
        vm.NextStep();
        Assert.Equal(WizardStep.AudioTest, vm.CurrentWizardStep);

        vm.PreviousStep();
        Assert.False(vm.HasButtonTested);
        Assert.True(vm.SkipOrdinaryButtonTestCommand.CanExecute(null));
        vm.SkipOrdinaryButtonTestCommand.Execute(null);
        Assert.Equal(WizardStep.AudioTest, vm.CurrentWizardStep);
        Assert.False(vm.HasButtonTested);
    }

    private static ConfigService CreateConfig()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"vib-test-{Guid.NewGuid():N}.json"));
        config.Current.SelectedDeviceId = "1234";
        config.Current.Devices.Add(new RemoteDevice
        {
            Id = "1234", BluetoothAddress = 0x1234, Name = "Test remote", IsConnected = true
        });
        return config;
    }

    [Fact]
    public void ButtonTest_RequiresFreshPressDuringStepFour()
    {
        using var manager = new WinRtBluetoothManager();
        using var vm = new OnboardingViewModel(CreateConfig(), manager) { IsDeviceConnected = true };
        vm.NotifyButtonPressed(RemoteButton.Up, 0x1234);
        Assert.False(vm.HasButtonTested);
        vm.CurrentStep = 3;
        vm.NextStep();
        Assert.Equal(3, vm.CurrentStep);
        vm.NotifyButtonPressed(RemoteButton.Ok, 0);
        vm.NotifyButtonPressed(RemoteButton.Ok, 0x5678);
        Assert.False(vm.HasButtonTested);
        vm.IsDeviceConnected = false;
        vm.NotifyButtonPressed(RemoteButton.Ok, 0x1234);
        Assert.False(vm.HasButtonTested);
        vm.IsDeviceConnected = true;
        vm.NotifyButtonPressed(RemoteButton.Ok, 0x1234);
        vm.NextStep();
        Assert.Equal(4, vm.CurrentStep);
        vm.PreviousStep();
        Assert.False(vm.HasButtonTested);
    }
    [Fact]
    public void VoiceArbiterAllowsOnlyOneContendingTransportAndReleasesForNextPress()
    {
        var arbiter = new VoiceSessionArbiter();
        using var first = new WinRtBluetoothManager(arbiter);
        using var second = new WinRtBluetoothManager(arbiter);
        bool a = false, b = false;
        Parallel.Invoke(() => a = arbiter.TryAcquire(first), () => b = arbiter.TryAcquire(second));

        Assert.NotEqual(a, b);
        var winner = a ? first : second;
        var loser = a ? second : first;
        Assert.Same(winner, arbiter.Owner);
        arbiter.Release(loser);
        Assert.Same(winner, arbiter.Owner);
        arbiter.Release(winner);
        Assert.True(arbiter.TryAcquire(loser));
        Assert.Same(loser, arbiter.Owner);
    }

    [Fact]
    public async Task OpeningWatchdog_ReleasesVoiceArbiterWhenAudioStartNeverArrives()
    {
        if (!OperatingSystem.IsWindows()) return;

        var arbiter = new VoiceSessionArbiter();
        using var first = new WinRtBluetoothManager(arbiter) { OpeningWatchdogTimeoutMsForTest = 120 };
        using var second = new WinRtBluetoothManager(arbiter);
        Assert.True(arbiter.TryAcquire(first));

        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(WinRtBluetoothManager).GetField("_voiceSessionStartedEmitted", flags)!.SetValue(first, true);
        typeof(WinRtBluetoothManager).GetField("_audioStartTcs", flags)!.SetValue(
            first, new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
        first.SetSessionStateForTest(BluetoothSessionState.Opening);
        typeof(WinRtBluetoothManager).GetMethod("StartOpeningWatchdogLocked", flags)!
            .Invoke(first, [0, 0, -1]);

        // The watchdog must release ownership even if a stale started-emitted flag is set.
        for (int i = 0; i < 100 && arbiter.Owner != null; i++)
            await Task.Delay(20);

        Assert.Null(arbiter.Owner);
        Assert.Equal(BluetoothSessionState.Idle, first.SessionState);
        Assert.True(arbiter.TryAcquire(second));
    }

    [Fact]
    public async Task HandleMicrophoneOpenWriteFailure_ReleasesArbiterWithStaleStartedFlag()
    {
        if (!OperatingSystem.IsWindows()) return;

        var arbiter = new VoiceSessionArbiter();
        using var first = new WinRtBluetoothManager(arbiter);
        using var second = new WinRtBluetoothManager(arbiter);
        Assert.True(arbiter.TryAcquire(first));

        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        typeof(WinRtBluetoothManager).GetField("_voiceSessionStartedEmitted", flags)!.SetValue(first, true);
        first.SetSessionStateForTest(BluetoothSessionState.Opening);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        typeof(WinRtBluetoothManager).GetField("_audioStartTcs", flags)!.SetValue(first, completion);

        Assert.False(first.HandleMicrophoneOpenWriteFailure(0, 0, completion));
        Assert.False(await completion.Task);
        Assert.Null(arbiter.Owner);
        Assert.Equal(BluetoothSessionState.Idle, first.SessionState);
        Assert.True(arbiter.TryAcquire(second));
    }

    [Fact]
    public void Gy3leButtonTest_FormatsCustomStarButtonInBothLanguages()
    {
        using var manager = new WinRtBluetoothManager();
        var config = CreateConfig();
        config.Current.Devices[0].ModelType = RemoteModelType.GoogleGY3LE;
        using var vm = new OnboardingViewModel(config, manager) { CurrentStep = 3, IsDeviceConnected = true };

        try
        {
            RemoteBuddy.Core.Localization.AppLocalization.SetLanguage(RemoteBuddy.Core.Localization.AppLocalization.ChineseCode);
            vm.NotifyButtonPressed(RemoteButton.Custom, 0x1234);
            Assert.True(vm.HasButtonTested);
            Assert.Contains("星号键 (★)", vm.LastPressedButtonName);

            RemoteBuddy.Core.Localization.AppLocalization.SetLanguage(RemoteBuddy.Core.Localization.AppLocalization.EnglishCode);
            vm.NotifyButtonPressed(RemoteButton.Custom, 0x1234);
            Assert.Contains("Star (★)", vm.LastPressedButtonName);
        }
        finally
        {
            RemoteBuddy.Core.Localization.AppLocalization.SetLanguage(RemoteBuddy.Core.Localization.AppLocalization.ChineseCode);
        }
    }

    [Fact]
    public void FullWizard_StartsAtDriverCheckWithVisualStepperAndFooterLanguage()
    {
        using var manager = new FakeOnboardingBluetoothManager();
        using var vm = new OnboardingViewModel(CreateConfig(), manager, WizardMode.Full);

        Assert.Equal(7, vm.TotalSteps);
        Assert.Equal(1, vm.CurrentStep);
        Assert.Equal(WizardStep.DriverCheck, vm.CurrentWizardStep);
        Assert.Equal(7, vm.StepItems.Count);
        Assert.True(vm.StepItems[0].IsCurrent);
        Assert.False(vm.StepItems[0].IsCompleted);
        Assert.Equal("1", vm.StepItems[0].BadgeText);
        Assert.Equal(1.0 / 7.0, vm.StepProgressFraction, precision: 6);
        Assert.True(vm.ShowFooterLanguageSelector);
        Assert.False(vm.ShowPreviousButton);

        vm.CurrentStep = 2;
        Assert.False(vm.ShowFooterLanguageSelector);
        Assert.True(vm.ShowPreviousButton);
        Assert.True(vm.StepItems[0].IsCompleted);
        Assert.Equal("✓", vm.StepItems[0].BadgeText);
        Assert.True(vm.StepItems[1].IsCurrent);

        vm.SelectedDevice = new RemoteDevice { Name = "B21", ModelType = RemoteModelType.GoogleTVG10 };
        Assert.Equal(7, vm.TotalSteps);
        Assert.Equal(7, vm.StepItems.Count);
        Assert.Equal(2.0 / 7.0, vm.StepProgressFraction, precision: 6);
    }

    [Fact]
    public void ElevationRelaunchResumesDriverCheckAndDeviceConnect()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-elevation-early-{Guid.NewGuid():N}.json");
        Guid driverId = Guid.NewGuid();
        Guid connectId = Guid.NewGuid();
        Guid invalidId = Guid.NewGuid();
        Guid invalidEnumToolId = Guid.NewGuid();
        Guid invalidEnumTriggerId = Guid.NewGuid();
        try
        {
            var config = new ConfigService(path);
            using var manager = new WinRtBluetoothManager();

            var driverDraft = new OnboardingElevationDraft(WizardMode.Full, WizardStep.DriverCheck,
                TargetInputTool.WeChatInput, VoiceTriggerMode.HoldToTalk, "Ctrl+F5", null);
            Assert.True(driverDraft.TrySave(path, driverId));
            var restoredDriver = Assert.IsType<OnboardingElevationDraft>(OnboardingElevationDraft.Consume(path, driverId));
            using var fullVm = new OnboardingViewModel(config, manager, restoredDriver.Mode);
            fullVm.CurrentStep = 3;
            fullVm.ResumeAfterElevation(restoredDriver);
            Assert.Equal(WizardStep.DriverCheck, fullVm.CurrentWizardStep);
            Assert.Equal(1, fullVm.CurrentStep);

            var connectDraft = new OnboardingElevationDraft(WizardMode.DeviceOnly, WizardStep.DeviceConnect,
                TargetInputTool.WeChatInput, VoiceTriggerMode.HoldToTalk, string.Empty, null);
            Assert.True(connectDraft.TrySave(path, connectId));
            var restoredConnect = Assert.IsType<OnboardingElevationDraft>(OnboardingElevationDraft.Consume(path, connectId));
            using var devVm = new OnboardingViewModel(config, manager, restoredConnect.Mode);
            devVm.CurrentStep = 3;
            devVm.ResumeAfterElevation(restoredConnect);
            Assert.Equal(WizardStep.DeviceConnect, devVm.CurrentWizardStep);
            Assert.Equal(1, devVm.CurrentStep);

            var invalidDraft = new OnboardingElevationDraft(WizardMode.Integration, WizardStep.DriverCheck,
                TargetInputTool.WeChatInput, VoiceTriggerMode.HoldToTalk, "Ctrl+F5", null);
            Assert.True(invalidDraft.TrySave(path, invalidId));
            Assert.Null(OnboardingElevationDraft.Consume(path, invalidId));

            var invalidToolDraft = new OnboardingElevationDraft(WizardMode.Full, WizardStep.DriverCheck,
                (TargetInputTool)999, VoiceTriggerMode.HoldToTalk, "Ctrl+F5", null);
            Assert.True(invalidToolDraft.TrySave(path, invalidEnumToolId));
            Assert.Null(OnboardingElevationDraft.Consume(path, invalidEnumToolId));

            var invalidTriggerDraft = new OnboardingElevationDraft(WizardMode.Full, WizardStep.DriverCheck,
                TargetInputTool.WeChatInput, (VoiceTriggerMode)999, "Ctrl+F5", null);
            Assert.True(invalidTriggerDraft.TrySave(path, invalidEnumTriggerId));
            Assert.Null(OnboardingElevationDraft.Consume(path, invalidEnumTriggerId));
        }
        finally
        {
            OnboardingElevationDraft.Delete(path, driverId);
            OnboardingElevationDraft.Delete(path, connectId);
            OnboardingElevationDraft.Delete(path, invalidId);
            OnboardingElevationDraft.Delete(path, invalidEnumToolId);
            OnboardingElevationDraft.Delete(path, invalidEnumTriggerId);
        }
    }

    private sealed class StubReadyUsbKeyboardSender : IUsbKeyboardSender
    {
        public bool IsReady => true;
        public UsbShortcutResult SendShortcut(string shortcut, bool hold) => UsbShortcutResult.Sent;
        public bool SendUp(string shortcut) => true;
        public bool Release() => true;
        public bool SendClick(string shortcut) => true;
        public bool SendKey(ushort virtualKey, bool isKeyUp) => true;
        public void Dispose() { }
    }

    [Fact]
    public async Task IntegrationMode_ShowsDriverAlertOnlyWhenVbCableOrUsbKeyboardNotReady()
    {
        var prevDriver = VirtualAudioAuditor.StatusOverride;
        var prevOutput = VirtualAudioAuditor.CableOutputOverride;
        try
        {
            VirtualAudioAuditor.StatusOverride = DriverReadinessStatus.NotInstalled;
            VirtualAudioAuditor.CableOutputOverride = CableOutputReadiness.Missing;

            using var manager = new FakeOnboardingBluetoothManager();
            using var readyUsb = new UsbKeyboardDriverViewModel(() => true, () => { },
                load: () => new StubReadyUsbKeyboardSender(), activate: _ => true);
            for (int i = 0; i < 50 && !readyUsb.IsReady; i++)
                await Task.Delay(20);
            Assert.True(readyUsb.IsReady);

            using var intVm = new OnboardingViewModel(CreateConfig(), manager, WizardMode.Integration)
            {
                UsbKeyboardDriver = readyUsb
            };
            // VB-CABLE missing -> alert shown.
            Assert.True(intVm.ShowIntegrationDriverAlert);
            Assert.True(intVm.ShowIntegrationDriverInstallCableButton);
            Assert.False(intVm.ShowIntegrationDriverFixUsbButton);

            VirtualAudioAuditor.StatusOverride = DriverReadinessStatus.Ready;
            VirtualAudioAuditor.CableOutputOverride = CableOutputReadiness.Unknown;
            intVm.RefreshDriverStatus();
            Assert.True(intVm.ShowIntegrationDriverAlert);
            Assert.Equal(AppLocalization.Get("Onboarding_Driver_OutputUnknown"), intVm.IntegrationDriverAlertMessage);

            // Both ready -> alert hidden.
            VirtualAudioAuditor.CableOutputOverride = CableOutputReadiness.Active;
            intVm.RefreshDriverStatus();
            Assert.False(intVm.ShowIntegrationDriverAlert);
            Assert.Empty(intVm.IntegrationDriverAlertMessage);

            // Transient Loading state with ready VB-CABLE -> alert stays hidden.
            using var gate = new ManualResetEventSlim(false);
            using var loadingUsb = new UsbKeyboardDriverViewModel(
                () => true,
                () => { },
                load: () =>
                {
                    gate.Wait(TimeSpan.FromSeconds(5));
                    return new StubReadyUsbKeyboardSender();
                },
                activate: _ => true);
            intVm.UsbKeyboardDriver = loadingUsb;
            Assert.False(loadingUsb.NeedsAttention);
            Assert.False(intVm.ShowIntegrationDriverAlert);
            gate.Set();
            for (int i = 0; i < 50 && !loadingUsb.IsReady; i++)
                await Task.Delay(20);
            Assert.True(loadingUsb.IsReady);

            // USB keyboard needs attention -> alert shown.
            using var needsAdminUsb = new UsbKeyboardDriverViewModel(() => false, () => { });
            for (int i = 0; i < 50 && !needsAdminUsb.NeedsAttention; i++)
                await Task.Delay(20);
            intVm.UsbKeyboardDriver = needsAdminUsb;
            Assert.True(intVm.ShowIntegrationDriverAlert);
            Assert.True(intVm.ShowIntegrationDriverFixUsbButton);

            // Full mode never shows the integration-only banner.
            using var fullVm = new OnboardingViewModel(CreateConfig(), manager, WizardMode.Full)
            {
                UsbKeyboardDriver = needsAdminUsb
            };
            Assert.False(fullVm.ShowIntegrationDriverAlert);
        }
        finally
        {
            VirtualAudioAuditor.StatusOverride = prevDriver;
            VirtualAudioAuditor.CableOutputOverride = prevOutput;
        }
    }

    [Fact]
    public void PairingGuideAndAudioTestPressHint_AdaptToRemoteModel()
    {
        using var manager = new FakeOnboardingBluetoothManager();
        using var vm = new OnboardingViewModel(CreateConfig(), manager, WizardMode.Full);

        Assert.Equal(new[]
        {
            RemoteModelType.GoogleG9N9N, RemoteModelType.G10SProBT, RemoteModelType.XiaomiRC003,
            RemoteModelType.GoogleTVG10, RemoteModelType.T1Remote, RemoteModelType.GoogleGY3LE
        }, vm.PairingGuideModels.Select(item => item.ModelType));
        var g10Guide = Assert.Single(vm.PairingGuideModels, m => m.ModelType == RemoteModelType.GoogleTVG10);
        Assert.False(g10Guide.IsBasicVoice);

        // Unknown model must not show a fallback Xiaomi illustration.
        vm.SelectedDevice = new RemoteDevice { Name = "Mystery Remote", ModelType = RemoteModelType.Unknown };
        Assert.False(vm.HasSelectedDeviceIllustration);
        Assert.Empty(vm.SelectedDeviceIllustrationPath);

        vm.SelectedDevice = new RemoteDevice { Name = "T1 Remote", ModelType = RemoteModelType.T1Remote };
        Assert.Equal(RemoteModelType.T1Remote, vm.SelectedPairingGuideModel);
        Assert.True(vm.HasSelectedDeviceIllustration);
        Assert.Equal(vm.VerificationVoicePressHint, vm.AudioTestVoicePressHint);
        string t1Hint = vm.AudioTestVoicePressHint;

        vm.SelectedDevice = new RemoteDevice { Name = "Xiaomi Remote", ModelType = RemoteModelType.XiaomiRC001 };
        Assert.Equal(RemoteModelType.XiaomiRC003, vm.SelectedPairingGuideModel);
        string xiaomiHint = vm.AudioTestVoicePressHint;
        Assert.NotEqual(t1Hint, xiaomiHint);

        vm.SelectedDevice = new RemoteDevice
        {
            Name = "Chromecast Remote",
            ModelType = RemoteModelType.GoogleG9N9N,
            VoiceButtonMode = G9N9NVoiceButtonMode.SmartToggle
        };
        Assert.Equal(RemoteModelType.GoogleG9N9N, vm.SelectedPairingGuideModel);
        string smartToggleHint = vm.AudioTestVoicePressHint;
        Assert.NotEqual(t1Hint, smartToggleHint);
        Assert.NotEqual(xiaomiHint, smartToggleHint);
    }

    [Fact]
    public void FullWizard_ConstructorSyncsPairingGuideFromConfiguredDevice()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-onb-init-{Guid.NewGuid():N}.json"));
        config.Current.SelectedDeviceId = "t1";
        config.Current.Devices.Add(new RemoteDevice
        {
            Id = "t1",
            BluetoothAddress = 0x2222,
            Name = "T1 Air Mouse",
            ModelType = RemoteModelType.T1Remote
        });

        using var manager = new FakeOnboardingBluetoothManager();
        using var vm = new OnboardingViewModel(config, manager, WizardMode.Full);

        Assert.Equal(RemoteModelType.T1Remote, vm.SelectedPairingGuideModel);
        Assert.True(vm.SelectedPairingGuide?.ModelType == RemoteModelType.T1Remote);
    }

    [Fact]
    public async Task ConnectDeviceAsync_RefiningUnknownToGY3LE_UpdatesGuideAndIllustration_AndOnnUsesDynamicStepTitle()
    {
        const ulong addr = 0x3333;
        var unknown = new RemoteDevice { Id = "u1", BluetoothAddress = addr, Name = "Google Remote", ModelType = RemoteModelType.Unknown };
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-onb-refine-{Guid.NewGuid():N}.json"));
        using var manager = new FakeOnboardingBluetoothManager();
        manager.ReadyAddresses.Add(addr);
        manager.DeviceInfoByAddress[addr] = new RemoteDeviceInformation(addr)
        {
            PnpId = (G9N9NProtocol.VendorId, G9N9NProtocol.GoogleStreamerProductId)
        };

        try
        {
            using var vm = new OnboardingViewModel(config, manager, WizardMode.Full) { CurrentStep = 2 };
            Assert.False(vm.HasSelectedDeviceIllustration);

            await vm.ConnectDeviceAsync(unknown);

            Assert.Equal(RemoteModelType.GoogleGY3LE, unknown.ModelType);
            Assert.Equal(RemoteModelType.GoogleGY3LE, vm.SelectedPairingGuideModel);
            Assert.True(vm.HasSelectedDeviceIllustration);

            vm.SelectedDevice = new RemoteDevice { Id = "g10-1", Name = "B21", ModelType = RemoteModelType.GoogleTVG10 };
            Assert.Equal(7, vm.TotalSteps);
            Assert.Equal(7, vm.StepItems.Count);
            Assert.Equal(RemoteModelType.GoogleTVG10, vm.SelectedPairingGuideModel);
            vm.CurrentStep = 4;
            Assert.Equal(WizardStep.AudioTest, vm.CurrentWizardStep);

            RemoteBuddy.Core.Localization.AppLocalization.SetLanguage(RemoteBuddy.Core.Localization.AppLocalization.ChineseCode);
            vm.RefreshLocalization();
            Assert.StartsWith("第 4 步：", vm.StepTitle);

            RemoteBuddy.Core.Localization.AppLocalization.SetLanguage(RemoteBuddy.Core.Localization.AppLocalization.EnglishCode);
            vm.RefreshLocalization();
            Assert.StartsWith("Step 4:", vm.StepTitle);
        }
        finally
        {
            RemoteBuddy.Core.Localization.AppLocalization.SetLanguage(RemoteBuddy.Core.Localization.AppLocalization.ChineseCode);
        }
    }

    [Fact]
    public void DriverCheck_ReadinessIndicatorsAndRefreshHighlight_ReflectActualState()
    {
        var prevDriver = VirtualAudioAuditor.StatusOverride;
        var prevOutput = VirtualAudioAuditor.CableOutputOverride;
        string prevLang = AppLocalization.LanguageSetting;
        try
        {
            VirtualAudioAuditor.StatusOverride = DriverReadinessStatus.Ready;
            VirtualAudioAuditor.CableOutputOverride = CableOutputReadiness.Active;

            var envVm = new EnvironmentViewModel(() => true);
            envVm.UpdateWudfGadgetAssetInfo(WudfGadgetAssetState.Verified, FridaGadgetAssets.DllSha256);
            envVm.ReportWudfTapDeviceState(0x111122223333, "G10_REMOTE", 1234, WudfTapStatus.Idle, "idle");

            using var manager = new FakeOnboardingBluetoothManager();
            using var vm = new OnboardingViewModel(CreateConfig(), manager, WizardMode.Full)
            {
                IsAdministratorCheck = () => true,
                EnvironmentVm = envVm
            };
            vm.NotifyAdminStatusChanged();

            RemoteBuddy.Core.Localization.AppLocalization.SetLanguage(RemoteBuddy.Core.Localization.AppLocalization.ChineseCode);
            vm.RefreshLocalization();
            Assert.True(vm.IsDriverCheckAdminReady);
            Assert.True(vm.IsVbCableReady);
            Assert.False(vm.HighlightDriverRefreshButton);
            Assert.Equal(AppLocalization.Get("Env_Badge_Ready"), vm.DriverCheckAdminBadgeText);
            Assert.Equal(AppLocalization.Get("Env_Badge_Ready"), vm.DriverCheckVbCableBadgeText);
            Assert.Equal(AppLocalization.Get("Env_Driver_Desc_Ready"), vm.DriverCheckVbCableDescription);
            Assert.DoesNotContain("✅", vm.DriverCheckVbCableDescription);
            Assert.DoesNotContain("⚠️", vm.DriverCheckVbCableDescription);

            RemoteBuddy.Core.Localization.AppLocalization.SetLanguage(RemoteBuddy.Core.Localization.AppLocalization.EnglishCode);
            vm.RefreshLocalization();
            Assert.Equal(AppLocalization.Get("Env_Badge_Ready"), vm.DriverCheckAdminBadgeText);
            Assert.Equal(AppLocalization.Get("Env_Badge_Ready"), vm.DriverCheckVbCableBadgeText);

            // Real Frida failure flips admin card out of ready state with matching failure badge.
            envVm.ReportWudfTapDeviceState(0x111122223333, "G10_REMOTE", 1234, WudfTapStatus.Failed, "inject_failed");
            Assert.False(vm.IsDriverCheckAdminReady);
            Assert.Equal(AppLocalization.Get("Env_Wudf_Badge_Failed"), vm.DriverCheckAdminBadgeText);
            envVm.ReportWudfTapDeviceState(0x111122223333, "G10_REMOTE", 1234, WudfTapStatus.Idle, "idle");
            Assert.True(vm.IsDriverCheckAdminReady);

            // NotInstalled -> install button shown, refresh not highlighted.
            vm.DriverStatus = DriverReadinessStatus.NotInstalled;
            Assert.True(vm.CanInstallCable);
            Assert.False(vm.HighlightDriverRefreshButton);
            Assert.Equal(AppLocalization.Get("Env_Badge_NotInstalled"), vm.DriverCheckVbCableBadgeText);

            // Ready + Disabled output -> refresh highlighted.
            vm.DriverStatus = DriverReadinessStatus.Ready;
            vm.CableOutputStatus = CableOutputReadiness.Disabled;
            Assert.False(vm.IsVbCableReady);
            Assert.False(vm.CanInstallCable);
            Assert.True(vm.HighlightDriverRefreshButton);

            // Ready + Unknown output -> refresh highlighted.
            vm.CableOutputStatus = CableOutputReadiness.Unknown;
            Assert.False(vm.IsVbCableReady);
            Assert.False(vm.CanInstallCable);
            Assert.True(vm.HighlightDriverRefreshButton);

            // Non-admin -> admin card not ready.
            vm.IsAdministratorCheck = () => false;
            vm.NotifyAdminStatusChanged();
            Assert.False(vm.IsDriverCheckAdminReady);
            Assert.Equal(AppLocalization.Get("Env_Admin_Badge_User"), vm.DriverCheckAdminBadgeText);
        }
        finally
        {
            VirtualAudioAuditor.StatusOverride = prevDriver;
            VirtualAudioAuditor.CableOutputOverride = prevOutput;
            AppLocalization.SetLanguage(prevLang);
        }
    }

    [Fact]
    public async Task CanProceedToNextStep_MatchesValidationGatesAcrossAllSteps()
    {
        var prevDriver = VirtualAudioAuditor.StatusOverride;
        var prevOutput = VirtualAudioAuditor.CableOutputOverride;
        try
        {
            VirtualAudioAuditor.StatusOverride = DriverReadinessStatus.NotInstalled;
            VirtualAudioAuditor.CableOutputOverride = CableOutputReadiness.Missing;

            using var manager = new FakeOnboardingBluetoothManager();
            using var vm = new OnboardingViewModel(CreateConfig(), manager, WizardMode.Full);
            var changedProps = new List<string>();
            vm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != null) changedProps.Add(e.PropertyName);
            };

            // Step 1: DriverCheck
            Assert.Equal(WizardStep.DriverCheck, vm.CurrentWizardStep);
            Assert.False(vm.CanProceedToNextStep);

            // Ready input with non-active CABLE Output stays blocked in both CanProceedToNextStep and NextStep().
            VirtualAudioAuditor.StatusOverride = DriverReadinessStatus.Ready;
            VirtualAudioAuditor.CableOutputOverride = CableOutputReadiness.Missing;
            vm.DriverStatus = DriverReadinessStatus.Ready;
            Assert.False(vm.CanProceedToNextStep);
            vm.NextStep();
            Assert.Equal(WizardStep.DriverCheck, vm.CurrentWizardStep);
            Assert.Equal(vm.DriverCheckVbCableDescription, vm.ValidationError);

            changedProps.Clear();
            VirtualAudioAuditor.CableOutputOverride = CableOutputReadiness.Active;
            vm.CableOutputStatus = CableOutputReadiness.Active;
            Assert.True(vm.CanProceedToNextStep);
            Assert.Contains(nameof(OnboardingViewModel.CanProceedToNextStep), changedProps);

            using var notReadyUsb = new UsbKeyboardDriverViewModel(() => false, () => { });
            for (int i = 0; i < 50 && !notReadyUsb.NeedsAttention; i++)
                await Task.Delay(20);
            vm.UsbKeyboardDriver = notReadyUsb;
            Assert.False(vm.CanProceedToNextStep);

            using var readyUsb = new UsbKeyboardDriverViewModel(() => true, () => { },
                load: () => new StubReadyUsbKeyboardSender(), activate: _ => true);
            for (int i = 0; i < 50 && !readyUsb.IsReady; i++)
                await Task.Delay(20);
            Assert.True(readyUsb.IsReady);
            vm.UsbKeyboardDriver = readyUsb;
            Assert.True(vm.CanProceedToNextStep);

            // Step 2: DeviceConnect
            vm.CurrentStep = 2;
            Assert.Equal(WizardStep.DeviceConnect, vm.CurrentWizardStep);
            Assert.False(vm.CanProceedToNextStep);
            vm.IsDeviceConnected = true;
            Assert.True(vm.CanProceedToNextStep);

            // Step 3: ButtonTest
            vm.CurrentStep = 3;
            Assert.Equal(WizardStep.ButtonTest, vm.CurrentWizardStep);
            Assert.False(vm.CanProceedToNextStep);
            vm.HasButtonTested = true;
            Assert.True(vm.CanProceedToNextStep);

            // Step 4: AudioTest
            vm.CurrentStep = 4;
            Assert.Equal(WizardStep.AudioTest, vm.CurrentWizardStep);
            Assert.False(vm.CanProceedToNextStep);
            vm.HasAudioTested = true;
            Assert.True(vm.CanProceedToNextStep);

            // Step 5: ImeConfig
            vm.CurrentStep = 5;
            Assert.Equal(WizardStep.ImeConfig, vm.CurrentWizardStep);
            vm.SelectedTool = TargetInputTool.WeChatInput;
            vm.TriggerMode = VoiceTriggerMode.HoldToTalk;
            vm.ShortcutText = "Ctrl+F5";
            Assert.True(vm.CanProceedToNextStep);

            vm.ShortcutText = string.Empty;
            Assert.False(vm.CanProceedToNextStep);
            vm.ShortcutText = "Ctrl+F5";
            Assert.True(vm.CanProceedToNextStep);

            vm.SelectedTool = TargetInputTool.Typeless;
            vm.TriggerMode = VoiceTriggerMode.HoldToTalk;
            Assert.True(vm.IsTriggerModeIncompatible);
            Assert.False(vm.CanProceedToNextStep);
            vm.FixIncompatibleTriggerMode();
            Assert.True(vm.CanProceedToNextStep);

            // Step 6: TranscriptionVerify
            vm.CurrentStep = 6;
            Assert.Equal(WizardStep.TranscriptionVerify, vm.CurrentWizardStep);
            Assert.False(vm.CanProceedToNextStep);

            var dev = new RemoteDevice { Id = "d1", BluetoothAddress = 0x1111, Name = "Test" };
            vm.SelectedDevice = dev;
            manager.ReadyAddresses.Add(dev.BluetoothAddress);

            vm.BeginTranscriptionTrial();
            vm.RecordVoiceShortcutDispatch(true);
            manager.RaiseAudioLevel(dev.BluetoothAddress, 0.5f);
            Assert.False(vm.CanProceedToNextStep);

            manager.RaiseVoiceSessionEnded(dev.BluetoothAddress);
            Assert.False(vm.CanProceedToNextStep);

            vm.TranscriptionTestText = "hello";
            Assert.False(vm.CanProceedToNextStep);

            vm.IsTranscriptionVerified = true;
            Assert.True(vm.CanProceedToNextStep);

            // External confirmation path
            vm.SelectedTool = TargetInputTool.Typeless;
            vm.TranscriptionTestText = string.Empty;
            vm.ConfirmExternalTranscription = true;
            Assert.False(vm.CanProceedToNextStep);
            vm.IsTranscriptionVerified = true;
            Assert.True(vm.CanProceedToNextStep);

            // Step 7: Complete
            vm.CurrentStep = 7;
            Assert.Equal(WizardStep.Complete, vm.CurrentWizardStep);
            Assert.True(vm.CanProceedToNextStep);
        }
        finally
        {
            VirtualAudioAuditor.StatusOverride = prevDriver;
            VirtualAudioAuditor.CableOutputOverride = prevOutput;
        }
    }

    [Fact]
    public void FullWizard_AppendsVoiceModeWhenUnderLimit_AndReplacesFifthWithFreshNameAndNotice()
    {
        var prevDriver = VirtualAudioAuditor.StatusOverride;
        var prevOutput = VirtualAudioAuditor.CableOutputOverride;
        string prevLang = AppLocalization.LanguageSetting;
        string path = Path.Combine(Path.GetTempPath(), $"rb-full-wizard-modes-{Guid.NewGuid():N}.json");
        try
        {
            VirtualAudioAuditor.StatusOverride = DriverReadinessStatus.Ready;
            VirtualAudioAuditor.CableOutputOverride = CableOutputReadiness.Active;

            var config = new ConfigService(path);
            var device = new RemoteDevice { Id = "d1", BluetoothAddress = 0x1122, Name = "Test Remote" };
            config.Update(cfg =>
            {
                cfg.Devices.Add(device);
                cfg.SelectedDeviceId = device.Id;
                cfg.VoiceInputModes.Save(new VoiceInputMode
                {
                    Tool = TargetInputTool.WeChatInput,
                    TriggerMode = VoiceTriggerMode.HoldToTalk,
                    Shortcut = "Ctrl+F5",
                    Name = "模式一"
                }, 0);
                cfg.VoiceInputModes.Select(0);
                cfg.SyncInputToolFromActiveVoiceMode();
            });

            using var manager = new FakeOnboardingBluetoothManager();
            manager.ReadyAddresses.Add(device.BluetoothAddress);

            // Under limit (1 mode) -> appends index 1 with no overwrite notice.
            using (var appendVm = new OnboardingViewModel(config, manager, WizardMode.Full))
            {
                Assert.Equal(1, appendVm.TargetVoiceModeIndex);
                Assert.False(appendVm.ShowFullWizardReplaceVoiceModeNotice);
                Assert.Equal(string.Empty, appendVm.FullWizardReplaceVoiceModeNoticeText);
                Assert.Equal(string.Empty, appendVm.CompletionVoiceModeAlias);
                Assert.Equal(TargetInputTool.WeChatInput, appendVm.SelectedTool);

                appendVm.ApplyPreset(nameof(TargetInputTool.DoubaoInput));
                appendVm.Complete();
                Assert.True(appendVm.IsCompleted);
            }

            Assert.Equal(2, config.Current.VoiceInputModes.Entries.Count);
            Assert.Equal("模式一", config.Current.VoiceInputModes.Entries[0].Name);
            Assert.Equal(TargetInputTool.DoubaoInput, config.Current.VoiceInputModes.Entries[1].Tool);
            Assert.Equal(1, config.Current.VoiceInputModes.ActiveIndex);
            Assert.Equal(TargetInputTool.DoubaoInput, config.Current.InputTool.Tool);

            // Fill to limit (5 modes) where slot 5 has a custom name.
            config.Update(cfg =>
            {
                cfg.VoiceInputModes.Save(new VoiceInputMode { Tool = TargetInputTool.WindowsDictation, TriggerMode = VoiceTriggerMode.ClickToToggle, Shortcut = "Win+H", Name = "模式三" }, 2);
                cfg.VoiceInputModes.Save(new VoiceInputMode { Tool = TargetInputTool.WisprFlow, TriggerMode = VoiceTriggerMode.HoldToTalk, Shortcut = "Ctrl+Win", Name = "模式四" }, 3);
                cfg.VoiceInputModes.Save(new VoiceInputMode { Tool = TargetInputTool.Typeless, TriggerMode = VoiceTriggerMode.ClickToToggle, Shortcut = "Ctrl+Alt+V", Name = "旧模式五" }, 4);
                cfg.VoiceInputModes.Select(0);
                cfg.SyncInputToolFromActiveVoiceMode();
            });

            using (var replaceVm = new OnboardingViewModel(config, manager, WizardMode.Full))
            {
                Assert.Equal(4, replaceVm.TargetVoiceModeIndex);
                Assert.Equal(TargetInputTool.WeChatInput, replaceVm.SelectedTool);
                Assert.Equal(string.Empty, replaceVm.CompletionVoiceModeAlias);
                Assert.Equal(
                    VoiceInputMode.DefaultName(TargetInputTool.WeChatInput, InputToolConfig.DefaultWeChatShortcut),
                    replaceVm.CompletionVoiceModeDisplayName);
                Assert.True(replaceVm.ShowFullWizardReplaceVoiceModeNotice);

                AppLocalization.SetLanguage(AppLocalization.ChineseCode);
                replaceVm.RefreshLocalization();
                Assert.Contains("旧模式五", replaceVm.FullWizardReplaceVoiceModeNoticeText);

                AppLocalization.SetLanguage(AppLocalization.EnglishCode);
                replaceVm.RefreshLocalization();
                Assert.Contains("旧模式五", replaceVm.FullWizardReplaceVoiceModeNoticeText);

                replaceVm.ApplyPreset(nameof(TargetInputTool.DoubaoInput));
                replaceVm.Complete();
                Assert.True(replaceVm.IsCompleted);
            }

            Assert.Equal(5, config.Current.VoiceInputModes.Entries.Count);
            Assert.Equal("模式一", config.Current.VoiceInputModes.Entries[0].Name);
            Assert.Equal(TargetInputTool.DoubaoInput, config.Current.VoiceInputModes.Entries[1].Tool);
            Assert.Equal("模式三", config.Current.VoiceInputModes.Entries[2].Name);
            Assert.Equal("模式四", config.Current.VoiceInputModes.Entries[3].Name);
            Assert.Equal(TargetInputTool.DoubaoInput, config.Current.VoiceInputModes.Entries[4].Tool);
            Assert.Equal(string.Empty, config.Current.VoiceInputModes.Entries[4].Name);
            Assert.Equal(4, config.Current.VoiceInputModes.ActiveIndex);
            Assert.Equal(TargetInputTool.DoubaoInput, config.Current.InputTool.Tool);
        }
        finally
        {
            VirtualAudioAuditor.StatusOverride = prevDriver;
            VirtualAudioAuditor.CableOutputOverride = prevOutput;
            AppLocalization.SetLanguage(prevLang);
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

}
