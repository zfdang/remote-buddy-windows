// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.InputTools;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Platform.Windows.Input;
using Xunit;

namespace RemoteBuddy.Tests;

public class VoiceInputToolCatalogTests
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
        public event Action<ulong>? BatteryLevelChanged;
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
    public void Catalog_CoversEveryTargetInputTool_AndPreservesExpectedDefaults()
    {
        var allTools = Enum.GetValues<TargetInputTool>();
        Assert.Equal(allTools.Length, VoiceInputToolCatalog.All.Count);
        foreach (var tool in allTools)
        {
            Assert.True(VoiceInputToolCatalog.TryGet(tool, out var def));
            Assert.Equal(tool, def.Tool);
            Assert.True(NativeInputSender.TryParseShortcut(def.DefaultShortcut, out _, out _),
                $"DefaultShortcut '{def.DefaultShortcut}' for {tool} must be parseable.");
            foreach (var mode in def.SupportedTriggerModes)
            {
                string modeDefault = def.GetDefaultShortcut(mode);
                Assert.True(NativeInputSender.TryParseShortcut(modeDefault, out _, out _),
                    $"Mode default shortcut '{modeDefault}' for {tool}/{mode} must be parseable.");
            }
        }

        Assert.True(InputToolConfig.UsesUsbIp(TargetInputTool.DoubaoInput));
        Assert.True(InputToolConfig.UsesUsbIp(TargetInputTool.Chatterfly));
        Assert.True(InputToolConfig.UsesUsbIp(TargetInputTool.WeChatInput));
        Assert.True(InputToolConfig.UsesUsbIp(TargetInputTool.Typeless));
        Assert.True(InputToolConfig.UsesUsbIp(TargetInputTool.WisprFlow));
        Assert.True(InputToolConfig.UsesUsbIp(TargetInputTool.WindowsDictation));
        Assert.True(InputToolConfig.UsesUsbIp(TargetInputTool.Custom));

        Assert.Equal(VoiceTriggerMode.ClickToToggle, VoiceInputToolCatalog.Get(TargetInputTool.Typeless).DefaultTriggerMode);
        Assert.Equal(VoiceTriggerMode.ClickToToggle, VoiceInputToolCatalog.Get(TargetInputTool.WindowsDictation).DefaultTriggerMode);
        Assert.Equal(VoiceTriggerMode.HoldToTalk, VoiceInputToolCatalog.Get(TargetInputTool.WeChatInput).DefaultTriggerMode);
        Assert.Equal(VoiceTriggerMode.HoldToTalk, VoiceInputToolCatalog.Get(TargetInputTool.WisprFlow).DefaultTriggerMode);

        Assert.Equal([VoiceTriggerMode.HoldToTalk, VoiceTriggerMode.ClickToToggle], VoiceInputToolCatalog.Get(TargetInputTool.DoubaoInput).SupportedTriggerModes);
        Assert.Equal([VoiceTriggerMode.HoldToTalk, VoiceTriggerMode.ClickToToggle], VoiceInputToolCatalog.Get(TargetInputTool.WeChatInput).SupportedTriggerModes);
        Assert.Equal([VoiceTriggerMode.ClickToToggle], VoiceInputToolCatalog.Get(TargetInputTool.Typeless).SupportedTriggerModes);
        Assert.Equal([VoiceTriggerMode.ClickToToggle], VoiceInputToolCatalog.Get(TargetInputTool.WindowsDictation).SupportedTriggerModes);
        Assert.True(VoiceInputToolCatalog.Get(TargetInputTool.WeChatInput).SupportsBothTriggerModes);
        Assert.True(VoiceInputToolCatalog.Get(TargetInputTool.DoubaoInput).SupportsBothTriggerModes);
        Assert.False(VoiceInputToolCatalog.Get(TargetInputTool.Typeless).SupportsBothTriggerModes);
    }

    [Fact]
    public void Catalog_DefinesStandaloneApplicationLaunchTargetsOnlyForStandaloneTools()
    {
        TargetInputTool[] standaloneTools =
        [
            TargetInputTool.Chatterfly,
            TargetInputTool.Typeless,
            TargetInputTool.WisprFlow
        ];

        foreach (var tool in Enum.GetValues<TargetInputTool>())
        {
            var definition = VoiceInputToolCatalog.Get(tool);
            bool expectedStandalone = standaloneTools.Contains(tool);
            Assert.Equal(expectedStandalone, definition.RequiresRunningApplication);
            if (expectedStandalone)
            {
                var target = Assert.IsType<RemoteBuddy.Core.Integrations.AppLaunchTarget>(definition.ApplicationLaunchTarget);
                Assert.NotEmpty(target.ProcessNames);
                Assert.NotEmpty(target.ExecutableNames);
                Assert.NotEmpty(target.CandidatePaths);
                Assert.NotEmpty(target.StartMenuKeywords!);
            }
            else
            {
                Assert.Null(definition.ApplicationLaunchTarget);
            }
        }
    }

    [Fact]
    public void Catalog_ProvidesNonEmptyLocalizedMetadataAndSetupInstructions_InBothLanguages()
    {
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            foreach (string lang in new[] { AppLocalization.ChineseCode, AppLocalization.EnglishCode })
            {
                AppLocalization.SetLanguage(lang);
                foreach (var def in VoiceInputToolCatalog.All)
                {
                    Assert.False(string.IsNullOrWhiteSpace(def.GetDisplayName()));
                    Assert.False(string.IsNullOrWhiteSpace(def.GetCardTitle()));
                    Assert.False(string.IsNullOrWhiteSpace(def.GetPresetButtonLabel()));
                    Assert.False(string.IsNullOrWhiteSpace(def.GetCardDescription()));
                    Assert.False(string.IsNullOrWhiteSpace(def.GetCardSummary()));
                    foreach (var mode in def.SupportedTriggerModes)
                    {
                        string instructions = def.FormatSetupInstructions(mode);
                        Assert.False(string.IsNullOrWhiteSpace(instructions));
                    }
                }
            }
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public void IntegrationsViewModel_And_OnboardingViewModel_BindDataDrivenTools()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-tool-catalog-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg => cfg.InputTool.Tool = TargetInputTool.DoubaoInput);

            using var integrationsVm = new IntegrationsViewModel(config);
            Assert.Equal(VoiceInputToolCatalog.All.Count(d => !d.IsFullWidthCard), integrationsVm.StandardToolCards.Count);
            Assert.Equal(VoiceInputToolCatalog.All.Count(d => d.IsFullWidthCard), integrationsVm.FullWidthToolCards.Count);
            Assert.Single(integrationsVm.StandardToolCards.Concat(integrationsVm.FullWidthToolCards), c => c.IsSelected);
            Assert.Equal(TargetInputTool.DoubaoInput,
                integrationsVm.StandardToolCards.Single(c => c.IsSelected).Tool);

            using var wizard = new OnboardingViewModel(config, new StubBluetoothManager(), WizardMode.Integration);
            Assert.Equal(VoiceInputToolCatalog.All.Count, wizard.AvailableInputTools.Count);
            Assert.Equal(TargetInputTool.DoubaoInput, wizard.AvailableInputTools.Single(t => t.IsSelected).Tool);

            wizard.ApplyPreset(nameof(TargetInputTool.Typeless));
            Assert.Equal(TargetInputTool.Typeless, wizard.SelectedTool);
            Assert.Equal("Ctrl+Alt+V", wizard.ShortcutText);
            Assert.Equal(VoiceTriggerMode.ClickToToggle, wizard.TriggerMode);
            Assert.Equal(TargetInputTool.Typeless, wizard.AvailableInputTools.Single(t => t.IsSelected).Tool);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void OnboardingViewModel_BlocksIncompatibleTriggerModeForTypeless_AndDoubaoSwitchesStepsByMode()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-tool-compat-{Guid.NewGuid():N}.json");
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.InputTool.Tool = TargetInputTool.Typeless;
                cfg.InputTool.TriggerMode = VoiceTriggerMode.HoldToTalk;
                cfg.InputTool.Shortcut = "Ctrl+Alt+V";
            });

            using var wizard = new OnboardingViewModel(config, new StubBluetoothManager(), WizardMode.Integration);
            Assert.True(wizard.IsTriggerModeIncompatible);
            Assert.False(wizard.CanChangeTriggerMode);
            Assert.False(wizard.ShowFixedTriggerModeInfo);

            wizard.NextStep();
            Assert.Equal(WizardStep.ImeConfig, wizard.CurrentWizardStep);
            Assert.False(string.IsNullOrWhiteSpace(wizard.ValidationError));

            wizard.FixIncompatibleTriggerMode();
            Assert.Equal(VoiceTriggerMode.ClickToToggle, wizard.TriggerMode);
            Assert.False(wizard.IsTriggerModeIncompatible);
            Assert.True(wizard.ShowFixedTriggerModeInfo);
            Assert.Equal(4, wizard.SetupStepItems.Count);
            Assert.Equal("Ctrl+Alt+V", wizard.SetupStepItems[1].HighlightBadge);

            // Doubao supports both Hold (RAlt) and Hands-Free (RAlt+Space) with mode-specific guidance.
            wizard.ApplyPreset(nameof(TargetInputTool.DoubaoInput));
            Assert.True(wizard.CanChangeTriggerMode);
            Assert.Equal(VoiceTriggerMode.HoldToTalk, wizard.TriggerMode);
            Assert.Equal("RAlt", wizard.ShortcutText);
            Assert.Contains("长按模式", wizard.SetupStepItems[0].Body);

            wizard.IsClickToToggle = true;
            Assert.False(wizard.IsTriggerModeIncompatible);
            Assert.Equal("RAlt+Space", wizard.ShortcutText);
            Assert.Contains("免按模式", wizard.SetupStepItems[0].Body);

            wizard.IsClickToToggle = false;
            Assert.Equal(VoiceTriggerMode.HoldToTalk, wizard.TriggerMode);
            Assert.Equal("RAlt", wizard.ShortcutText);
            Assert.Contains("长按模式", wizard.SetupStepItems[0].Body);

            // Custom user shortcut must be preserved across trigger mode toggles.
            wizard.ShortcutText = "F2";
            wizard.IsClickToToggle = true;
            Assert.Equal("F2", wizard.ShortcutText);
            wizard.IsClickToToggle = false;
            Assert.Equal("F2", wizard.ShortcutText);

            // WeChat recommends HoldToTalk by default, while allowing users to opt into ClickToToggle.
            wizard.ApplyPreset(nameof(TargetInputTool.WeChatInput));
            Assert.Equal(VoiceTriggerMode.HoldToTalk, wizard.TriggerMode);
            Assert.True(wizard.CanChangeTriggerMode);
            Assert.False(wizard.ShowFixedTriggerModeInfo);
            Assert.Contains("按住说话", wizard.SetupStepItems[0].Body);

            wizard.IsClickToToggle = true;
            Assert.False(wizard.IsTriggerModeIncompatible);
            Assert.Contains("启动语音输入", wizard.SetupStepItems[0].Body);

            wizard.IsClickToToggle = false;
            Assert.Equal(VoiceTriggerMode.HoldToTalk, wizard.TriggerMode);
            Assert.Contains("按住说话", wizard.SetupStepItems[0].Body);

            wizard.ApplyPreset(nameof(TargetInputTool.DoubaoInput));
            wizard.IsClickToToggle = true;
            wizard.NextStep();
            Assert.Equal(WizardStep.TranscriptionVerify, wizard.CurrentWizardStep);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void IntegrationsViewModel_ExposesCardMetadata_AndConflictWarning()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-int-cards-{Guid.NewGuid():N}.json");
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.InputTool.Tool = TargetInputTool.Typeless;
                cfg.InputTool.TriggerMode = VoiceTriggerMode.HoldToTalk;
                cfg.InputTool.Shortcut = "Ctrl+Alt+V";
            });

            WizardMode? openedMode = null;
            using var vm = new IntegrationsViewModel(
                config,
                openWizard: mode => openedMode = mode);

            Assert.True(vm.HasModeCompatibilityWarning);
            Assert.Contains("点按快捷键切换", vm.ModeCompatibilityWarningText);
            Assert.True(vm.UsesUsbKeyboard);
            Assert.False(string.IsNullOrWhiteSpace(vm.TransportSummaryText));

            var doubaoCard = vm.StandardToolCards.Single(c => c.Tool == TargetInputTool.DoubaoInput);
            Assert.False(doubaoCard.IsSelected);
            Assert.True(doubaoCard.RequiresUsbKeyboard);
            Assert.Contains("RAlt", doubaoCard.DefaultShortcutBadge);
            Assert.False(string.IsNullOrWhiteSpace(doubaoCard.Summary));

            var typelessCard = vm.StandardToolCards.Single(c => c.Tool == TargetInputTool.Typeless);
            Assert.True(typelessCard.IsSelected);
            Assert.True(typelessCard.RequiresUsbKeyboard);

            vm.RunWizardCommand.Execute(null);
            Assert.Equal(WizardMode.Integration, openedMode);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public async Task IntegrationsViewModel_NavigatesToPermissions_AndReactsToUsbDriverStateChanges()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-int-usb-{Guid.NewGuid():N}.json");
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
            var config = new ConfigService(path);
            config.Update(cfg => cfg.InputTool.Tool = TargetInputTool.DoubaoInput);

            string? navigatedPage = null;
            using var nonAdminDriver = new UsbKeyboardDriverViewModel(() => false, () => { });
            using var nonAdminVm = new IntegrationsViewModel(
                config,
                getUsbKeyboardDriver: () => nonAdminDriver,
                navigate: page => navigatedPage = page);

            nonAdminVm.OpenPermissionsCommand.Execute(null);
            Assert.Equal("Permissions", navigatedPage);
            Assert.Contains("需管理员权限", nonAdminVm.TransportSummaryText);

            var keyboard = new StubUsbKeyboardSender();
            int loads = 0;
            using var adminDriver = new UsbKeyboardDriverViewModel(
                () => true,
                () => { },
                () => ++loads == 1 ? null : keyboard,
                sender => ((StubUsbKeyboardSender)sender).Activate());

            using var adminVm = new IntegrationsViewModel(
                config,
                getUsbKeyboardDriver: () => adminDriver);

            var changedProperties = new List<string>();
            adminVm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName != null) changedProperties.Add(args.PropertyName);
            };

            await adminDriver.PendingOperation;
            Assert.Contains("需要注意", adminVm.TransportSummaryText);
            await adminDriver.CheckAsync();
            Assert.Contains(nameof(IntegrationsViewModel.TransportSummaryText), changedProperties);

            Assert.Contains("已就绪", adminVm.TransportSummaryText);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void IntegrationsViewModel_ManagesUpToThreeModes_AndPreservesActiveOnEdit()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-int-modes-{Guid.NewGuid():N}.json");
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.VoiceInputModes.Save(new VoiceInputMode
                {
                    Tool = TargetInputTool.WeChatInput,
                    TriggerMode = VoiceTriggerMode.HoldToTalk,
                    Shortcut = "Ctrl+F5"
                }, 0);
                cfg.VoiceInputModes.Save(new VoiceInputMode
                {
                    Tool = TargetInputTool.DoubaoInput,
                    TriggerMode = VoiceTriggerMode.HoldToTalk,
                    Shortcut = "RAlt",
                    Name = "豆包翻译"
                }, 1);
                cfg.SyncInputToolFromActiveVoiceMode();
            });

            int? requestedIndex = null;
            using var vm = new IntegrationsViewModel(
                config,
                openIntegrationWizard: idx => requestedIndex = idx);

            Assert.Equal(2, vm.VoiceModes.Count);
            Assert.False(vm.VoiceModes[0].ShowTopDivider);
            Assert.True(vm.VoiceModes[1].ShowTopDivider);
            Assert.False(vm.HasShortcuts);
            Assert.True(vm.CanAddMode);
            Assert.True(vm.VoiceModes[0].IsActive);
            Assert.False(vm.VoiceModes[1].IsActive);
            Assert.True(vm.VoiceModes[1].HasCustomName);
            Assert.Equal("豆包翻译", vm.VoiceModes[1].DisplayName);

            vm.AddModeCommand.Execute(null);
            Assert.Equal(2, requestedIndex);
            vm.EditModeCommand.Execute(1);
            Assert.Equal(1, requestedIndex);

            vm.ActivateModeCommand.Execute(1);
            Assert.Equal(1, config.Current.VoiceInputModes.ActiveIndex);
            Assert.Equal(TargetInputTool.DoubaoInput, vm.SelectedTool);

            vm.DeleteModeCommand.Execute(1);
            Assert.Single(vm.VoiceModes);
            Assert.Equal(0, config.Current.VoiceInputModes.ActiveIndex);
            Assert.True(vm.VoiceModes[0].CanDelete);

            vm.DeleteModeCommand.Execute(0);
            Assert.Empty(vm.VoiceModes);
            Assert.False(vm.HasVoiceModes);
            Assert.Equal(AppLocalization.Get("VoiceMode_Empty"), vm.VoiceModesHintText);
            Assert.Equal(string.Empty, config.Current.InputTool.Shortcut);
            Assert.Empty(new ConfigService(path).Current.VoiceInputModes.Entries);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    private sealed class StubUsbKeyboardSender : IUsbKeyboardSender
    {
        public bool IsReady { get; private set; }
        public bool Activate() => IsReady = true;
        public UsbShortcutResult SendShortcut(string shortcut, bool hold) =>
            (hold ? SendDown(shortcut) : SendClick(shortcut)) ? UsbShortcutResult.Sent :
                IsReady ? UsbShortcutResult.Conflict : UsbShortcutResult.DeviceFailure;

        public bool SendDown(string shortcut) => throw new NotSupportedException();
        public bool SendUp(string shortcut) => throw new NotSupportedException();
        public bool Release() => throw new NotSupportedException();
        public bool SendClick(string shortcut) => throw new NotSupportedException();
        public bool SendKey(ushort virtualKey, bool isKeyUp) => throw new NotSupportedException();
        public void Dispose() => IsReady = false;
    }

    [Fact]
    public void WeChatInputTool_BuildSetupSteps_MatchesWeChatSettingsUiAndUsesHoldToTalk()
    {
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            var tool = VoiceInputToolCatalog.Get(TargetInputTool.WeChatInput);

            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
            var zhSteps = tool.BuildSetupSteps(VoiceTriggerMode.HoldToTalk);
            Assert.Contains("按住说话", zhSteps.ModeInstruction);
            Assert.Contains("启动语音输入", zhSteps.ModeInstruction);
            Assert.Contains("按住说话", zhSteps.ShortcutInstruction);
            Assert.Contains("快捷键全局生效", zhSteps.GlobalInstruction);
            Assert.Contains("语音输入 → 麦克风", zhSteps.MicrophoneInstruction);
            Assert.Contains("自动检测", zhSteps.MicrophoneInstruction);

            var zhTapSteps = tool.BuildSetupSteps(VoiceTriggerMode.ClickToToggle);
            Assert.Contains("启动语音输入", zhTapSteps.ModeInstruction);
            Assert.Contains("启动语音输入", zhTapSteps.ShortcutInstruction);

            AppLocalization.SetLanguage(AppLocalization.EnglishCode);
            var enSteps = tool.BuildSetupSteps(VoiceTriggerMode.HoldToTalk);
            Assert.Contains("Hold to Talk", enSteps.ModeInstruction);
            Assert.Contains("Global Shortcut", enSteps.GlobalInstruction);
            Assert.Contains("Auto Detect", enSteps.MicrophoneInstruction);

            var enTapSteps = tool.BuildSetupSteps(VoiceTriggerMode.ClickToToggle);
            Assert.Contains("Start Voice Input", enTapSteps.ModeInstruction);
            Assert.Contains("Start Voice Input", enTapSteps.ShortcutInstruction);
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }
}
