// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Integrations;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;
using RemoteBuddy.Platform.Windows.Input;
using Xunit;

namespace RemoteBuddy.Tests;

public class MainViewModelTests
{
    private sealed class FakeUsbKeyboardSender : IUsbKeyboardSender
    {
        public List<string> DownCalls { get; } = [];
        public List<string> UpCalls { get; } = [];
        public List<string> ClickCalls { get; } = [];
        public List<(ushort Vk, bool IsKeyUp)> KeyCalls { get; } = [];
        public int ReleaseCalls { get; private set; }
        public bool IsReady { get; set; } = true;
        public bool NextResult { get; set; } = true;
        public Action<string>? OnDown { get; set; }

        public UsbShortcutResult SendShortcut(string shortcut, bool hold) =>
            (hold ? SendDown(shortcut) : SendClick(shortcut)) ? UsbShortcutResult.Sent :
                IsReady ? UsbShortcutResult.Conflict : UsbShortcutResult.DeviceFailure;

        public bool SendDown(string shortcut)
        {
            DownCalls.Add(shortcut);
            OnDown?.Invoke(shortcut);
            return NextResult;
        }

        public bool SendUp(string shortcut)
        {
            UpCalls.Add(shortcut);
            return NextResult;
        }

        public bool Release()
        {
            ReleaseCalls++;
            return NextResult;
        }

        public bool SendClick(string shortcut)
        {
            ClickCalls.Add(shortcut);
            return NextResult;
        }

        public bool SendKey(ushort virtualKey, bool isKeyUp)
        {
            KeyCalls.Add((virtualKey, isKeyUp));
            return NextResult;
        }

        public void Dispose() { }
    }

    private sealed class FakeCommonPhraseInserter : ICommonPhraseInserter
    {
        public CommonPhraseTarget? CapturedTarget { get; set; } = new(new nint(0x1001), 4242, new nint(0x2002), "1.2");
        public bool TargetActive { get; set; } = true;
        public List<string> InsertedTexts { get; } = [];
        public List<CommonPhraseTarget?> InsertedTargets { get; } = [];

        public CommonPhraseTarget? CaptureTarget() => CapturedTarget;
        public bool IsTargetActive(CommonPhraseTarget target) => TargetActive && Equals(CapturedTarget, target);
        public void RestorePendingClipboard() { }
        public bool InsertText(string text, CommonPhraseTarget? expectedTarget = null)
        {
            if (expectedTarget != null && !IsTargetActive(expectedTarget)) return false;
            InsertedTexts.Add(text);
            InsertedTargets.Add(expectedTarget);
            return true;
        }
    }

    private sealed class FakeAppComposerFocus : IAppComposerFocus
    {
        private static readonly AppFocusTarget Target = new(1, 2, "chatgpt", "ChatGPT");
        public TaskCompletionSource<AppFocusResult> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Token { get; private set; }
        public bool Foreground { get; set; } = true;
        public CapturedForegroundApp? CapturedForeground { get; set; }
        public CustomIntegrationInputTarget? CustomTarget { get; set; }
        public bool FocusEnabled { get; set; } = true;
        public int CaptureCount { get; private set; }
        public int FocusCallCount { get; private set; }

        public CapturedForegroundApp? CaptureForeground()
        {
            CaptureCount++;
            return CapturedForeground;
        }

        public AppFocusTarget? Capture(AppConfig config) =>
            FocusEnabled ? (CustomTarget != null ? Target with { CustomTarget = CustomTarget } : Target) : null;

        public AppFocusTarget? ResolveFocusTarget(CapturedForegroundApp foreground, AppConfig config)
        {
            var resolved = AppIntegrationPolicy.ResolveActiveFocusTarget(
                config,
                foreground.ProcessName,
                foreground.ExecutablePath,
                foreground.PackageFamilyName);
            return resolved == null
                ? null
                : new AppFocusTarget(foreground.Window, foreground.ProcessId, resolved.IntegrationId, resolved.DisplayName, resolved.CustomTarget);
        }

        public bool IsForeground(AppFocusTarget target) => Foreground;
        public bool IsForeground(nint window, uint processId) => Foreground;
        public Task<AppFocusResult> FocusAsync(AppFocusTarget target, Func<bool> isVoiceLive, CancellationToken cancellationToken)
        {
            FocusCallCount++;
            Token = cancellationToken;
            return Completion.Task;
        }
    }

    private sealed class TestBluetoothManager : IBluetoothManager
    {
        public bool IsScanning { get; private set; }
        public bool IsConnected { get; set; } = false;
        public bool IsReady { get; set; } = false;
        public bool IsStreaming => VoiceDeviceAddress != 0;
        public HashSet<ulong> ReadyAddresses { get; } = [];
        public ulong VoiceDeviceAddress { get; set; }
        public IReadOnlyCollection<ulong> ConnectedDeviceAddresses => ReadyAddresses.Count > 0
            ? ReadyAddresses.ToArray()
            : (IsConnected && ConnectedDeviceAddress != 0 ? [ConnectedDeviceAddress] : []);
        public bool IsDeviceReady(ulong address) => ReadyAddresses.Contains(address) ||
            (IsReady && IsConnected && address != 0 && address == ConnectedDeviceAddress);
        public Task<bool> StartVoiceSessionAsync(ulong address)
        {
            if (VoiceDeviceAddress != 0) return Task.FromResult(false);
            VoiceDeviceAddress = address;
            return StartVoiceSessionAsync();
        }
        public Task<bool> StopVoiceSessionAsync(ulong address)
        {
            if (VoiceDeviceAddress != address) return Task.FromResult(false);
            VoiceDeviceAddress = 0;
            return StopVoiceSessionAsync();
        }
        public float CurrentGain { get; set; } = RemoteDevice.DefaultMicrophoneGain;
        public BluetoothSessionState SessionState => BluetoothSessionState.Idle;
        public string ConnectedDeviceName { get; set; } = string.Empty;
        public ulong ConnectedDeviceAddress { get; set; } = 0;
        public Guid? ConnectedDeviceContainerId { get; set; } = null;
        public RemoteDeviceInformation? ConnectedDeviceInformation { get; set; }
        public G9N9NVoiceButtonMode VoiceButtonMode { get; set; } = G9N9NVoiceButtonMode.SmartToggle;

        public event Action<RemoteDevice>? DeviceDiscovered { add { } remove { } }
        public event Action<ulong, bool, string>? ConnectionStatusChanged;
        public event Action<ulong>? ConnectedDeviceInformationChanged { add { } remove { } }
        public event Action<ulong, float>? AudioLevelChanged { add { } remove { } }
        public event Action<ulong>? VoiceButtonPressed;
        public event Action<ulong>? VoiceSessionStarted;
        public event Action<ulong>? VoiceSessionEnded;
        public event Action<ulong, string>? AudioOutputFailed;
        public event Action<ulong>? VoiceAudioInactivityTimedOut;
        public event Action<ulong, RemoteButton, bool>? GattButtonEvent;

        public int StartVoiceSessionCount { get; private set; }
        public int StopVoiceSessionCount { get; private set; }
        public int ResetVoiceStateCount { get; private set; }
        private readonly object _callsLock = new();
        public List<string> LifecycleCalls { get; } = [];
        public List<ulong> DisconnectedAddresses { get; } = [];
        public List<ulong> ConnectedAddresses { get; } = [];
        public List<ulong> VoiceSettingsAppliedAddresses { get; } = [];
        public Func<ulong, Task<bool>>? ConnectAsyncOverride { get; set; }
        public int NotifySystemResumeCount { get; private set; }
        public List<(ulong Address, bool IsDown, HidVoiceSearchSource Source)> HidVoiceSearchFallbackCalls { get; } = [];
        public void NotifyHidVoiceSearchFallback(ulong address, bool isDown = true, HidVoiceSearchSource source = HidVoiceSearchSource.Unknown) =>
            HidVoiceSearchFallbackCalls.Add((address, isDown, source));
        public void SetDeviceVoiceSettings(RemoteDevice device)
        {
            lock (_callsLock)
            {
                VoiceSettingsAppliedAddresses.Add(device.BluetoothAddress);
                LifecycleCalls.Add($"voiceSettings:0x{device.BluetoothAddress:X12}");
            }
        }
        public void NotifySystemResume()
        {
            lock (_callsLock)
            {
                NotifySystemResumeCount++;
                LifecycleCalls.Add("resume");
            }
        }
        public void DisconnectDevice(ulong address)
        {
            lock (_callsLock)
            {
                DisconnectedAddresses.Add(address);
                LifecycleCalls.Add($"disconnect:0x{address:X12}");
            }
        }
        public void RaiseConnectionStatusChanged(bool connected, string name, ulong address = 0) =>
            ConnectionStatusChanged?.Invoke(address != 0 ? address : ConnectedDeviceAddress, connected, name);
        public void RaiseVoiceButtonPressed(ulong address) => VoiceButtonPressed?.Invoke(address);
        public void RaiseVoiceSessionStarted(ulong address)
        {
            VoiceDeviceAddress = address;
            VoiceSessionStarted?.Invoke(address);
        }
        public void RaiseVoiceSessionEnded(ulong address)
        {
            if (VoiceDeviceAddress == address) VoiceDeviceAddress = 0;
            VoiceSessionEnded?.Invoke(address);
        }
        public void RaiseAudioOutputFailed(ulong address, string reason) => AudioOutputFailed?.Invoke(address, reason);
        public void RaiseVoiceAudioInactivityTimedOut(ulong address) => VoiceAudioInactivityTimedOut?.Invoke(address);
        public void RaiseGattButtonEvent(ulong address, RemoteButton button, bool isDown) => GattButtonEvent?.Invoke(address, button, isDown);

        public void StartScanning() => IsScanning = true;
        public void StopScanning() => IsScanning = false;
        public Task DiscoverPairedRemotesAsync() => Task.CompletedTask;
        public void StartScan() => StartScanning();
        public void StopScan() => StopScanning();
        public Task<bool> ConnectAsync(ulong bluetoothAddress)
        {
            lock (_callsLock)
            {
                ConnectedAddresses.Add(bluetoothAddress);
                LifecycleCalls.Add($"connect:0x{bluetoothAddress:X12}");
            }
            return ConnectAsyncOverride is { } handler ? handler(bluetoothAddress) : Task.FromResult(true);
        }
        public void Disconnect() { }
        public Task<bool> StartVoiceSessionAsync()
        {
            StartVoiceSessionCount++;
            return Task.FromResult(true);
        }
        public Task<bool> StopVoiceSessionAsync()
        {
            StopVoiceSessionCount++;
            return Task.FromResult(true);
        }
        public void ResetVoiceState()
        {
            ResetVoiceStateCount++;
            VoiceDeviceAddress = 0;
        }
        public void Dispose() { }
    }

    [Theory]
    [InlineData((int)AppFocusResult.ExistingInput)]
    [InlineData((int)AppFocusResult.ComposerFocused)]
    [InlineData((int)AppFocusResult.ComposerUnavailable)]
    public async Task AppIntegration_WaitsForFocusResultBeforeSendingVoiceShortcut(int result)
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-focus-{Guid.NewGuid():N}.json"));
        AppIntegrationPolicy.SetFocusMode(config.Current, AppIntegrationEntry.CatalogId("chatgpt"), AppFocusMode.BuiltIn);
        var bluetooth = new TestBluetoothManager();
        var focus = new FakeAppComposerFocus();
        var sent = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeUsb = new FakeUsbKeyboardSender { OnDown = shortcut => sent.TrySetResult(shortcut) };
        using var vm = new MainViewModel(config, bluetooth)
        {
            AppComposerFocusForTest = focus,
            IsAdministratorForTest = () => true,
            UsbKeyboardForTest = fakeUsb
        };

        bluetooth.RaiseVoiceSessionStarted(1);
        Assert.True(focus.Token.CanBeCanceled);
        Assert.False(sent.Task.IsCompleted);
        focus.Completion.SetResult((AppFocusResult)result);
        Assert.Equal(InputToolConfig.DefaultWeChatShortcut, await sent.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);
        bluetooth.RaiseVoiceSessionEnded(1);
    }

    [Theory]
    [InlineData("textbox", true)]
    [InlineData("searchbox", true)]
    [InlineData("combobox", true)]
    [InlineData(" TextBox ", true)]
    [InlineData("SEARCHBOX", true)]
    [InlineData("button", false)]
    [InlineData("region", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsEditableAriaRole_MatchesUnifiedEditableRoles(string? role, bool expected)
    {
        Assert.Equal(expected, AppComposerFocus.IsEditableAriaRole(role));
    }

    [Theory]
    [InlineData((int)AppFocusResult.ComposerUnavailable, false)]
    [InlineData((int)AppFocusResult.ComposerUnavailable, true)]
    [InlineData((int)AppFocusResult.TimedOut, false)]
    [InlineData((int)AppFocusResult.TimedOut, true)]
    public async Task AppIntegration_FocusFailureSilentlyProceedsWithoutHud(int result, bool isCustom)
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-focus-hud-{Guid.NewGuid():N}.json"));
        var customTarget = isCustom
            ? new CustomIntegrationInputTarget
            {
                Kind = CustomIntegrationTargetKind.WindowCoordinate,
                Coordinate = new CustomIntegrationCoordinateTarget
                {
                    HorizontalRatio = 0.5,
                    VerticalRatio = 0.85,
                    BottomInset = 80
                }
            }
            : null;
        if (isCustom)
        {
            Assert.True(AppIntegrationPolicy.SaveRecordedCustomFocusTarget(config.Current, AppIntegrationEntry.CatalogId("chatgpt"), customTarget!));
        }
        else
        {
            AppIntegrationPolicy.SetFocusMode(config.Current, AppIntegrationEntry.CatalogId("chatgpt"), AppFocusMode.BuiltIn);
        }

        var bluetooth = new TestBluetoothManager();
        var focus = new FakeAppComposerFocus
        {
            CustomTarget = customTarget
        };
        var sent = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeUsb = new FakeUsbKeyboardSender { OnDown = shortcut => sent.TrySetResult(shortcut) };
        using var vm = new MainViewModel(config, bluetooth)
        {
            AppComposerFocusForTest = focus,
            IsAdministratorForTest = () => true,
            UsbKeyboardForTest = fakeUsb
        };

        bluetooth.RaiseVoiceSessionStarted(1);
        focus.Completion.SetResult((AppFocusResult)result);
        Assert.Equal(InputToolConfig.DefaultWeChatShortcut, await sent.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);
        bluetooth.RaiseVoiceSessionEnded(1);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(UiaIds.ControlTypeWindow)]
    [InlineData(UiaIds.ControlTypePane)]
    [InlineData(UiaIds.ControlTypeGroup)]
    [InlineData(UiaIds.ControlTypeCustom)]
    public void FocusBuiltInCoordinateFallback_AcceptsUnreadableContainerWhileForeground(int? focusedType)
    {
        var fallback = new ComposerCoordinateFallback(0.68, 0.85, 320, 400, 100);
        int clicks = 0;
        var result = AppComposerFocus.FocusBuiltInCoordinateFallbackCore(
            integrationId: "wechat",
            fallback: fallback,
            checkTarget: () => null,
            elapsed: System.Diagnostics.Stopwatch.StartNew(),
            skipExistingInputCheck: false,
            isEligibleWindow: () => true,
            tryGetWindowRect: () => (0, 0, 1000, 700),
            getDpiScale: () => 1.0,
            isPointInTargetWindow: (_, _) => true,
            isClickPointPermitted: (_, _) => (true, UiaIds.ControlTypePane),
            hasEditableFocus: () => false,
            sendClick: (_, _) => { clicks++; return true; },
            readFocusedElementInfo: () => (focusedType, false),
            isTargetForeground: () => true,
            sleepMs: _ => { });

        Assert.Equal(1, clicks);
        Assert.Equal(AppFocusResult.ComposerFocused, result);
    }

    [Fact]
    public void FocusBuiltInCoordinateFallback_HandlesConfirmedRejectedAndPreFocusedCases()
    {
        var fallback = new ComposerCoordinateFallback(0.68, 0.85, 320, 400, 100);
        int clicks = 0;

        // Pre-existing editable focus returns ExistingInput without clicking.
        var existing = AppComposerFocus.FocusBuiltInCoordinateFallbackCore(
            "wechat", fallback, () => null, System.Diagnostics.Stopwatch.StartNew(),
            skipExistingInputCheck: false,
            isEligibleWindow: () => true,
            tryGetWindowRect: () => (0, 0, 1000, 700),
            getDpiScale: () => 1.0,
            isPointInTargetWindow: (_, _) => true,
            isClickPointPermitted: (_, _) => (true, null),
            hasEditableFocus: () => true,
            sendClick: (_, _) => { clicks++; return true; },
            readFocusedElementInfo: () => (null, false),
            isTargetForeground: () => true,
            sleepMs: _ => { });
        Assert.Equal(AppFocusResult.ExistingInput, existing);
        Assert.Equal(0, clicks);

        // Click followed by editable focus returns ComposerFocused.
        int focusChecks = 0;
        var confirmed = AppComposerFocus.FocusBuiltInCoordinateFallbackCore(
            "wechat", fallback, () => null, System.Diagnostics.Stopwatch.StartNew(),
            skipExistingInputCheck: false,
            isEligibleWindow: () => true,
            tryGetWindowRect: () => (0, 0, 1000, 700),
            getDpiScale: () => 1.0,
            isPointInTargetWindow: (_, _) => true,
            isClickPointPermitted: (_, _) => (true, UiaIds.ControlTypeEdit),
            hasEditableFocus: () => ++focusChecks >= 2,
            sendClick: (_, _) => { clicks++; return true; },
            readFocusedElementInfo: () => (UiaIds.ControlTypeButton, false),
            isTargetForeground: () => true,
            sleepMs: _ => { });
        Assert.Equal(AppFocusResult.ComposerFocused, confirmed);
        Assert.Equal(1, clicks);

        // Non-composer interactive control (Button) fails confirmation.
        clicks = 0;
        var buttonFocused = AppComposerFocus.FocusBuiltInCoordinateFallbackCore(
            "wechat", fallback, () => null, System.Diagnostics.Stopwatch.StartNew(),
            skipExistingInputCheck: false,
            isEligibleWindow: () => true,
            tryGetWindowRect: () => (0, 0, 1000, 700),
            getDpiScale: () => 1.0,
            isPointInTargetWindow: (_, _) => true,
            isClickPointPermitted: (_, _) => (true, UiaIds.ControlTypePane),
            hasEditableFocus: () => false,
            sendClick: (_, _) => { clicks++; return true; },
            readFocusedElementInfo: () => (UiaIds.ControlTypeButton, false),
            isTargetForeground: () => true,
            sleepMs: _ => { });
        Assert.Equal(AppFocusResult.ComposerUnavailable, buttonFocused);
        Assert.Equal(1, clicks);

        // Excluded/sensitive focused element fails confirmation even on container control type.
        var excludedFocused = AppComposerFocus.FocusBuiltInCoordinateFallbackCore(
            "wechat", fallback, () => null, System.Diagnostics.Stopwatch.StartNew(),
            skipExistingInputCheck: false,
            isEligibleWindow: () => true,
            tryGetWindowRect: () => (0, 0, 1000, 700),
            getDpiScale: () => 1.0,
            isPointInTargetWindow: (_, _) => true,
            isClickPointPermitted: (_, _) => (true, UiaIds.ControlTypeCustom),
            hasEditableFocus: () => false,
            sendClick: (_, _) => true,
            readFocusedElementInfo: () => (UiaIds.ControlTypeCustom, true),
            isTargetForeground: () => true,
            sleepMs: _ => { });
        Assert.Equal(AppFocusResult.ComposerUnavailable, excludedFocused);

        // Guard checks reject ineligible, too-small, occluded, and sensitive hit-test points without clicking.
        clicks = 0;
        Assert.Equal(AppFocusResult.ComposerUnavailable, AppComposerFocus.FocusBuiltInCoordinateFallbackCore(
            "wechat", fallback, () => null, System.Diagnostics.Stopwatch.StartNew(), false,
            () => false, () => (0, 0, 1000, 700), () => 1.0, (_, _) => true, (_, _) => (true, null),
            () => false, (_, _) => { clicks++; return true; }, () => (null, false), () => true, _ => { }));
        Assert.Equal(AppFocusResult.ComposerUnavailable, AppComposerFocus.FocusBuiltInCoordinateFallbackCore(
            "wechat", fallback, () => null, System.Diagnostics.Stopwatch.StartNew(), false,
            () => true, () => (0, 0, 200, 200), () => 1.0, (_, _) => true, (_, _) => (true, null),
            () => false, (_, _) => { clicks++; return true; }, () => (null, false), () => true, _ => { }));
        Assert.Equal(AppFocusResult.ComposerUnavailable, AppComposerFocus.FocusBuiltInCoordinateFallbackCore(
            "wechat", fallback, () => null, System.Diagnostics.Stopwatch.StartNew(), false,
            () => true, () => (0, 0, 1000, 700), () => 1.0, (_, _) => false, (_, _) => (true, null),
            () => false, (_, _) => { clicks++; return true; }, () => (null, false), () => true, _ => { }));
        Assert.Equal(AppFocusResult.ComposerUnavailable, AppComposerFocus.FocusBuiltInCoordinateFallbackCore(
            "wechat", fallback, () => null, System.Diagnostics.Stopwatch.StartNew(), false,
            () => true, () => (0, 0, 1000, 700), () => 1.0, (_, _) => true, (_, _) => (false, UiaIds.ControlTypeButton),
            () => false, (_, _) => { clicks++; return true; }, () => (null, false), () => true, _ => { }));
        Assert.Equal(0, clicks);

        // Losing foreground after click returns ForegroundChanged / ComposerUnavailable as reported.
        var lostForeground = AppComposerFocus.FocusBuiltInCoordinateFallbackCore(
            "wechat", fallback, () => null, System.Diagnostics.Stopwatch.StartNew(), false,
            () => true, () => (0, 0, 1000, 700), () => 1.0, (_, _) => true, (_, _) => (true, null),
            () => false, (_, _) => true, () => (null, false), () => false, _ => { });
        Assert.Equal(AppFocusResult.ComposerUnavailable, lostForeground);

        var changedBefore = AppComposerFocus.FocusBuiltInCoordinateFallbackCore(
            "wechat", fallback, () => AppFocusResult.ForegroundChanged, System.Diagnostics.Stopwatch.StartNew(), false,
            () => true, () => (0, 0, 1000, 700), () => 1.0, (_, _) => true, (_, _) => (true, null),
            () => false, (_, _) => true, () => (null, false), () => true, _ => { });
        Assert.Equal(AppFocusResult.ForegroundChanged, changedBefore);
    }

    [Fact]
    public void AppIntegration_DoesNotSendShortcutToChangedForeground()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-focus-{Guid.NewGuid():N}.json"));
        AppIntegrationPolicy.SetFocusMode(config.Current, AppIntegrationEntry.CatalogId("chatgpt"), AppFocusMode.BuiltIn);
        var bluetooth = new TestBluetoothManager();
        var focus = new FakeAppComposerFocus { Foreground = false };
        focus.Completion.SetResult(AppFocusResult.ComposerFocused);
        var fakeUsb = new FakeUsbKeyboardSender();
        using var vm = new MainViewModel(config, bluetooth)
        {
            AppComposerFocusForTest = focus,
            IsAdministratorForTest = () => true,
            UsbKeyboardForTest = fakeUsb
        };

        bluetooth.RaiseVoiceSessionStarted(1);
        Assert.Equal(1, bluetooth.StopVoiceSessionCount);
        bluetooth.RaiseVoiceSessionEnded(1);
        Assert.Empty(fakeUsb.DownCalls);
        Assert.Empty(fakeUsb.UpCalls);
    }

    [Fact]
    public void AppIntegration_VoiceEndCancelsPendingFocusWithoutDispatch()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-focus-{Guid.NewGuid():N}.json"));
        AppIntegrationPolicy.SetFocusMode(config.Current, AppIntegrationEntry.CatalogId("chatgpt"), AppFocusMode.BuiltIn);
        var bluetooth = new TestBluetoothManager();
        var focus = new FakeAppComposerFocus();
        var fakeUsb = new FakeUsbKeyboardSender();
        using var vm = new MainViewModel(config, bluetooth)
        {
            AppComposerFocusForTest = focus,
            IsAdministratorForTest = () => true,
            UsbKeyboardForTest = fakeUsb
        };

        bluetooth.RaiseVoiceSessionStarted(1);
        bluetooth.RaiseVoiceSessionEnded(1);
        Assert.True(focus.Token.IsCancellationRequested);
        focus.Completion.SetResult(AppFocusResult.ComposerFocused);
        Assert.Empty(fakeUsb.DownCalls);
        Assert.Empty(fakeUsb.UpCalls);
        Assert.Equal(0, bluetooth.StopVoiceSessionCount);
    }

    [Fact]
    public void AppIntegration_ComposerMatchingUsesOnlyExplicitControlMetadata()
    {
        Assert.Equal("wechat", AppComposerFocus.GetIntegrationId("Weixin"));
        Assert.Equal("chatgpt", AppComposerFocus.GetIntegrationId("ChatGPT"));
        Assert.Null(AppComposerFocus.GetIntegrationId("WeType"));
        Assert.Null(AppComposerFocus.GetIntegrationId("msedge"));
        Assert.True(AppIntegrationCatalog.ScoreComposer("chatgpt", "prompt-textarea", "Ask anything") > 0);
        Assert.True(AppIntegrationCatalog.ScoreComposer("antigravity", "", "Message input") > 0);
        Assert.True(AppIntegrationCatalog.ScoreComposer("deepseek", "", "描述你想要构建的内容, / 调用指令, @ 文件或对话") > 0);
        Assert.Equal(0, AppIntegrationCatalog.ScoreComposer("deepseek", "", "搜索会话名称"));
        Assert.Equal(0, AppIntegrationCatalog.ScoreComposer("wechat", "chat-input-field", "搜索"));
        Assert.Equal(0, AppIntegrationCatalog.ScoreComposer("claude", "", "Password"));
        Assert.Equal(0, AppIntegrationCatalog.ScoreComposer("chatgpt", "", "Type here"));
    }

    [Fact]
    public void AppIntegration_RecognizesWorkBuddyAppProcess()
    {
        // WorkBuddy.exe in the install root is only a launcher; the window that
        // actually takes foreground belongs to versions\<version>\WorkBuddy-app.exe.
        Assert.Equal("workbuddy", AppComposerFocus.GetIntegrationId("WorkBuddy-app"));
        Assert.Equal("workbuddy", AppComposerFocus.GetIntegrationId("workbuddy-app"));
        Assert.Equal("workbuddy", AppComposerFocus.GetIntegrationId("WorkBuddy"));
        var processNames = WindowsApplicationLauncher.GetPresetProcessNames(PresetApplication.WorkBuddy);
        Assert.Contains("WorkBuddy-app", processNames);
        Assert.Contains("WorkBuddy", processNames);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [Fact]
    public void NativeUiAutomation_CreatesUia3ClientAndReadsDesktopBounds()
    {
        var uia = NativeUiAutomation.Create(connectionTimeoutMs: 200, transactionTimeoutMs: 350);
        var cache = uia.CreateCacheRequest();
        cache.TreeScope = UiaIds.TreeScopeElement;
        cache.AutomationElementMode = UiaIds.AutomationElementModeFull;
        cache.AddProperty(UiaIds.PropertyControlType);
        cache.AddProperty(UiaIds.PropertyBoundingRectangle);

        var editCond = uia.CreatePropertyCondition(UiaIds.PropertyControlType, UiaIds.ControlTypeEdit);
        var enabledCond = uia.CreatePropertyCondition(UiaIds.PropertyIsEnabled, true);
        var andCond = uia.CreateAndCondition(editCond, enabledCond);
        var orCond = uia.CreateOrCondition(editCond, andCond);
        Assert.NotNull(orCond);

        var root = uia.GetRootElementBuildCache(cache);
        Assert.NotEqual(0, root.CurrentControlType);
        Assert.NotEqual(0, root.CachedControlType);

        var currentRect = root.CurrentBoundingRectangle;
        var cachedRect = root.CachedBoundingRectangle;
        Assert.True(currentRect.Right >= currentRect.Left && currentRect.Bottom >= currentRect.Top);
        if (GetSystemMetrics(0) > 0 && GetSystemMetrics(1) > 0)
        {
            Assert.True(currentRect.Width > 0 && currentRect.Height > 0);
        }
        Assert.Equal(currentRect.Left, cachedRect.Left);
        Assert.Equal(currentRect.Top, cachedRect.Top);
        Assert.Equal(currentRect.Right, cachedRect.Right);
        Assert.Equal(currentRect.Bottom, cachedRect.Bottom);
    }

    [Fact]
    public void AppIntegration_WorkBuddyCandidateSelectionPrefersExplicitThenButtonThenBottom()
    {
        var explicitWins = AppComposerFocus.SelectWorkBuddyCandidateIndex(
        [
            new AppComposerFocus.WorkBuddyEditCandidate(0, HasExplicitScore: false, HasComposerButton: true, Width: 1298, Bottom: 1400),
            new AppComposerFocus.WorkBuddyEditCandidate(1, HasExplicitScore: true, HasComposerButton: false, Width: 1298, Bottom: 800)
        ], windowTop: 0, windowHeight: 1516);
        Assert.Equal(1, explicitWins);

        var buttonWins = AppComposerFocus.SelectWorkBuddyCandidateIndex(
        [
            new AppComposerFocus.WorkBuddyEditCandidate(0, HasExplicitScore: false, HasComposerButton: false, Width: 1298, Bottom: 1400),
            new AppComposerFocus.WorkBuddyEditCandidate(1, HasExplicitScore: false, HasComposerButton: true, Width: 1298, Bottom: 1000)
        ], windowTop: 0, windowHeight: 1516);
        Assert.Equal(1, buttonWins);

        var bottomWins = AppComposerFocus.SelectWorkBuddyCandidateIndex(
        [
            new AppComposerFocus.WorkBuddyEditCandidate(0, HasExplicitScore: false, HasComposerButton: false, Width: 1298, Bottom: 900),
            new AppComposerFocus.WorkBuddyEditCandidate(1, HasExplicitScore: false, HasComposerButton: false, Width: 1298, Bottom: 1350)
        ], windowTop: 0, windowHeight: 1516);
        Assert.Equal(1, bottomWins);

        var rejectsTopOrNarrow = AppComposerFocus.SelectWorkBuddyCandidateIndex(
        [
            new AppComposerFocus.WorkBuddyEditCandidate(0, HasExplicitScore: false, HasComposerButton: false, Width: 1298, Bottom: 200),
            new AppComposerFocus.WorkBuddyEditCandidate(1, HasExplicitScore: false, HasComposerButton: false, Width: 100, Bottom: 1350)
        ], windowTop: 0, windowHeight: 1516);
        Assert.Equal(-1, rejectsTopOrNarrow);

        var rejectsMissingWindowBounds = AppComposerFocus.SelectWorkBuddyCandidateIndex(
        [
            new AppComposerFocus.WorkBuddyEditCandidate(0, HasExplicitScore: false, HasComposerButton: false, Width: 1298, Bottom: 1350)
        ], windowTop: 0, windowHeight: 0);
        Assert.Equal(-1, rejectsMissingWindowBounds);

        var upperHalfNewSessionWithButtonWins = AppComposerFocus.SelectWorkBuddyCandidateIndex(
        [
            new AppComposerFocus.WorkBuddyEditCandidate(0, HasExplicitScore: false, HasComposerButton: true, Width: 1317, Bottom: 675)
        ], windowTop: 0, windowHeight: 1516);
        Assert.Equal(0, upperHalfNewSessionWithButtonWins);

        var upperHalfNewSessionWithoutButtonRejects = AppComposerFocus.SelectWorkBuddyCandidateIndex(
        [
            new AppComposerFocus.WorkBuddyEditCandidate(0, HasExplicitScore: false, HasComposerButton: false, Width: 1317, Bottom: 675)
        ], windowTop: 0, windowHeight: 1516);
        Assert.Equal(-1, upperHalfNewSessionWithoutButtonRejects);

        Assert.True(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.AnyComposerButton, ["语音输入 Ctrl+D 或长按 Alt"]));
        Assert.True(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.AnyComposerButton, ["Voice input Ctrl+D"]));
        Assert.True(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.AnyComposerButton, ["发送"]));
        Assert.True(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.AnyComposerButton, ["Send message"]));
        Assert.True(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.AnyComposerButton, ["停止"]));
        Assert.True(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.AnyComposerButton, ["Stop generating"]));
        Assert.False(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.AnyComposerButton, ["搜索", "新建任务"]));
    }

    [Fact]
    public void AppIntegration_IsButtonAdjacentToEditorMatchesNearbyAndRejectsDistant()
    {
        var workBuddyEdit = new NativeRect { Left = 915, Top = 528, Right = 2232, Bottom = 675 };
        var workBuddyVoice = new NativeRect { Left = 2136, Top = 696, Right = 2193, Bottom = 753 };
        var workBuddySend = new NativeRect { Left = 2206, Top = 695, Right = 2265, Bottom = 754 };
        Assert.True(AppComposerFocus.IsButtonAdjacentToEditor(workBuddyEdit, workBuddyVoice));
        Assert.True(AppComposerFocus.IsButtonAdjacentToEditor(workBuddyEdit, workBuddySend));

        var deepSeekEdit = new NativeRect { Left = 829, Top = 795, Right = 2204, Bottom = 887 };
        var deepSeekSend = new NativeRect { Left = 2136, Top = 907, Right = 2197, Bottom = 968 };
        Assert.True(AppComposerFocus.IsButtonAdjacentToEditor(deepSeekEdit, deepSeekSend));

        var inlineEdit = new NativeRect { Left = 500, Top = 1300, Right = 1800, Bottom = 1360 };
        var inlineSend = new NativeRect { Left = 1812, Top = 1305, Right = 1860, Bottom = 1355 };
        Assert.True(AppComposerFocus.IsButtonAdjacentToEditor(inlineEdit, inlineSend));

        var deepSeekSidebarSearch = new NativeRect { Left = 362, Top = 455, Right = 370, Bottom = 490 };
        Assert.False(AppComposerFocus.IsButtonAdjacentToEditor(deepSeekSidebarSearch, deepSeekSend));

        var distantTopEdit = new NativeRect { Left = 700, Top = 100, Right = 1500, Bottom = 140 };
        var distantBottomSend = new NativeRect { Left = 2200, Top = 1400, Right = 2260, Bottom = 1460 };
        Assert.False(AppComposerFocus.IsButtonAdjacentToEditor(distantTopEdit, distantBottomSend));

        Assert.False(AppComposerFocus.IsButtonAdjacentToEditor(default, workBuddySend));
        Assert.False(AppComposerFocus.IsButtonAdjacentToEditor(workBuddyEdit, default));
    }

    [Fact]
    public void AppIntegration_TryComputeClickPointValidatesBounds()
    {
        Assert.True(AppComposerFocus.TryComputeClickPoint(938, 1245, 1298, 113, out int x, out int y));
        Assert.Equal(1587, x);
        Assert.Equal(1302, y);

        Assert.False(AppComposerFocus.TryComputeClickPoint(100, 100, 3, 20, out _, out _));
        Assert.False(AppComposerFocus.TryComputeClickPoint(100, 100, 20, 3, out _, out _));
        Assert.False(AppComposerFocus.TryComputeClickPoint(double.NaN, 100, 100, 40, out _, out _));
        Assert.False(AppComposerFocus.TryComputeClickPoint(100, 100, double.PositiveInfinity, 40, out _, out _));
    }

    [Fact]
    public void AppIntegration_MatchesChatGptCodexComposerAndButtons()
    {
        Assert.True(AppIntegrationCatalog.ScoreComposer("chatgpt", "", "随心输入") > 0);
        Assert.True(AppIntegrationCatalog.ScoreComposer("chatgpt", "", "Ask Codex anything") > 0);
        Assert.Equal(0, AppIntegrationCatalog.ScoreComposer("chatgpt", "", "Type here"));

        Assert.True(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.VoiceAndSendButtons, ["听写", "发送"]));
        Assert.True(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.VoiceAndSendButtons, ["Dictate", "Stop"]));
        Assert.False(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.VoiceAndSendButtons, ["发送"]));
        Assert.False(AppIntegrationCatalog.MatchesAdjacentButtons(ComposerAdjacentButtonMode.VoiceAndSendButtons, ["听写"]));

        Assert.Equal(-1, AppComposerFocus.SelectChatGptFallbackEditIndex(
        [
            new AppComposerFocus.ChatGptEditCandidate(0, HasComposerButtons: false, Width: 1000, Bottom: 200),
            new AppComposerFocus.ChatGptEditCandidate(1, HasComposerButtons: false, Width: 100, Bottom: 1400)
        ], windowTop: 0, windowHeight: 1516));

        Assert.Equal(1, AppComposerFocus.SelectChatGptFallbackEditIndex(
        [
            new AppComposerFocus.ChatGptEditCandidate(0, HasComposerButtons: false, Width: 1000, Bottom: 200),
            new AppComposerFocus.ChatGptEditCandidate(1, HasComposerButtons: false, Width: 1247, Bottom: 1413)
        ], windowTop: 0, windowHeight: 1516));

        Assert.Equal(0, AppComposerFocus.SelectChatGptFallbackEditIndex(
        [
            new AppComposerFocus.ChatGptEditCandidate(0, HasComposerButtons: true, Width: 1247, Bottom: 1300),
            new AppComposerFocus.ChatGptEditCandidate(1, HasComposerButtons: false, Width: 1247, Bottom: 1450)
        ], windowTop: 0, windowHeight: 1516));

        Assert.Equal(-1, AppComposerFocus.SelectChatGptFallbackEditIndex(
        [
            new AppComposerFocus.ChatGptEditCandidate(0, HasComposerButtons: false, Width: 1247, Bottom: 1413)
        ], windowTop: 0, windowHeight: 0));
    }

    [Fact]
    public void MainViewModel_InitialState_LoadsConfigAndDefaults()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-mvm-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager();
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            Assert.Equal("General", vm.ActivePageName);
            Assert.False(vm.IsConnected);
            Assert.Equal("未连接设备", vm.ConnectedDeviceName);
            Assert.False(vm.IsVoiceActive);
            Assert.Equal(0f, vm.CurrentAudioLevel);
            Assert.NotNull(vm.GeneralVm);
            Assert.NotNull(vm.EnvironmentVm);
            Assert.NotNull(vm.DevicesVm);
            Assert.NotNull(vm.IntegrationsVm);
            Assert.NotNull(vm.MappingVm);
            Assert.NotNull(vm.AppIntegrationVm);
            Assert.NotNull(vm.AboutVm);
            Assert.NotNull(vm.SettingsVm);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MainViewModel_Navigate_UpdatesActivePageName()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-mvm-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager();
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            vm.Navigate("General");
            Assert.Equal("General", vm.ActivePageName);

            vm.Navigate("Permissions");
            Assert.Equal("Permissions", vm.ActivePageName);

            vm.Navigate("Devices");
            Assert.Equal("Devices", vm.ActivePageName);

            vm.Navigate("Integrations");
            Assert.Equal("Integrations", vm.ActivePageName);

            vm.Navigate("Mapping");
            Assert.Equal("Mapping", vm.ActivePageName);

            vm.Navigate("AppIntegration");
            Assert.Equal("AppIntegration", vm.ActivePageName);

            vm.Navigate("About");
            Assert.Equal("About", vm.ActivePageName);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MainViewModel_HandleDeviceRemoval_DoesNotThrow()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-mvm-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager();
            const ulong addr = 0x4754514C6FCC;
            var dev = new RemoteDevice
            {
                Id = "g9",
                Name = "Chromecast Remote",
                BluetoothAddress = addr,
                ModelType = RemoteModelType.GoogleG9N9N
            };
            config.Current.Devices.Add(dev);
            bt.IsConnected = true;
            bt.IsReady = true;
            bt.ConnectedDeviceAddress = addr;
            bt.ReadyAddresses.Add(addr);
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            vm.HandleDeviceRemoval(new IntPtr(0x1234));
            Assert.Equal("General", vm.ActivePageName);
            Assert.Single(vm.MappingVm.Devices);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MainViewModel_Connection_SynchronizesVoiceButtonModeToBluetoothManager()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-mvm-vbm-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var device = new RemoteDevice
            {
                Id = "DEV_G9N9N",
                Name = "Chromecast Remote",
                BluetoothAddress = 0x4754514C6FCC,
                VoiceButtonMode = G9N9NVoiceButtonMode.HoldToTalk
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            var bt = new TestBluetoothManager
            {
                VoiceButtonMode = G9N9NVoiceButtonMode.SmartToggle
            };

            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };
            bt.RaiseConnectionStatusChanged(true, "Chromecast Remote");

            Assert.Equal(G9N9NVoiceButtonMode.HoldToTalk, bt.VoiceButtonMode);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MainViewModel_VoiceButtonFromActiveRemote_TriggersVoiceSession()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-mvm-voice-active-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var g9n9n = new RemoteDevice
            {
                Id = "DEV_G9N9N",
                Name = "Chromecast Remote",
                BluetoothAddress = 0x4754514C6FCC,
            };
            config.Current.Devices.Add(g9n9n);
            config.Current.SelectedDeviceId = g9n9n.Id;
            config.Current.InputTool.TriggerMode = VoiceTriggerMode.ClickToToggle;

            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = 0x4754514C6FCC
            };

            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            // Press voice button from active remote (WUDF tap)
            vm.HandleDeviceButton(g9n9n.BluetoothAddress, RemoteButton.Voice, true, MainViewModel.InputSource.WudfTap);

            Assert.Equal(1, bt.StartVoiceSessionCount);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MainViewModel_MappingPress_IsolatedToSelectedDevice(bool hasObsoleteDisabledSetting)
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-mvm-map-iso-{Guid.NewGuid():N}.json");
        try
        {
            if (hasObsoleteDisabledSetting)
                File.WriteAllText(path, """{"CustomMappingEnabled":false}""");

            var config = new ConfigService(path);
            var g9n9n = new RemoteDevice
            {
                Id = "DEV_G9N9N",
                Name = "Chromecast Remote",
                BluetoothAddress = 0x4754514C6FCC,
            };
            var xiaomi = new RemoteDevice
            {
                Id = "DEV_XIAOMI",
                Name = "Xiaomi Remote",
                BluetoothAddress = 0xA4C138123456,
            };
            config.Current.Devices.Add(g9n9n);
            config.Current.Devices.Add(xiaomi);
            config.Current.SelectedDeviceId = g9n9n.Id;

            // Connect to G9N9N
            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = 0x4754514C6FCC
            };

            var mappedActions = new List<ButtonAction>();
            using var vm = new MainViewModel(config, bt, action => mappedActions.Add(action.Action))
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };
            vm.Navigate("Mapping");
            vm.MappingVm.SelectedDevice = xiaomi; // Viewing Xiaomi in UI

            RemoteButton? pressedButton = null;
            vm.MappingVm.HardwareButtonPressed += btn => pressedButton = btn;

            // Event from G9N9N (active Bluetooth address) arrives
            vm.HandleDeviceButton(g9n9n.BluetoothAddress, RemoteButton.Home, true, MainViewModel.InputSource.WudfTap);
            Assert.Equal([ButtonAction.TaskView], mappedActions);

            // Since Xiaomi is selected in Mapping UI but event was from G9N9N, MappingVm should NOT receive press
            Assert.Null(pressedButton);

            // Now switch Mapping UI to view G9N9N
            vm.MappingVm.SelectedDevice = g9n9n;
            vm.HandleDeviceButton(g9n9n.BluetoothAddress, RemoteButton.Back, true, MainViewModel.InputSource.WudfTap);

            // Now it matches, so MappingVm should receive press
            Assert.Equal(RemoteButton.Back, pressedButton);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(RemoteModelType.XiaomiRC003)]
    [InlineData(RemoteModelType.T1Remote)]
    public void MainViewModel_Onboarding_OnlyAcceptsButtonsFromSelectedRemote(RemoteModelType model)
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-mvm-onb-iso-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var g9n9n = new RemoteDevice
            {
                Id = "DEV_G9N9N",
                Name = "Chromecast Remote",
                BluetoothAddress = 0x4754514C6FCC,
            };
            var xiaomi = new RemoteDevice
            {
                Id = "DEV_XIAOMI",
                Name = "Xiaomi Remote",
                BluetoothAddress = 0xA4C138123456,
                ModelType = model
            };
            config.Current.Devices.Add(g9n9n);
            config.Current.Devices.Add(xiaomi);

            // System currently connected to G9N9N
            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = 0x4754514C6FCC
            };
            bt.ReadyAddresses.Add(g9n9n.BluetoothAddress);
            bt.ReadyAddresses.Add(xiaomi.BluetoothAddress);

            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            // Start onboarding for Xiaomi
            using var onboardingVm = new OnboardingViewModel(config, bt, WizardMode.DeviceOnly);
            onboardingVm.SelectedDevice = xiaomi;
            onboardingVm.IsDeviceConnected = true;
            onboardingVm.CurrentStep = 2; // Step 2 is ButtonTest in DeviceOnly mode
            vm.ActiveOnboardingVm = onboardingVm;

            // Source-less keyboard input and a different remote cannot verify the selected device.
            vm.HandleRawButtonEvent(IntPtr.Zero, RemoteButton.Back, true);
            vm.HandleRawButtonEvent(new IntPtr(123), RemoteButton.Back, true);
            vm.HandleDeviceButton(g9n9n.BluetoothAddress, RemoteButton.Back, true, MainViewModel.InputSource.WudfTap);

            // Xiaomi onboarding must NOT receive G9N9N's button press
            Assert.False(onboardingVm.HasButtonTested);
            Assert.NotEqual("已按下: 返回键", onboardingVm.LastPressedButtonName);

            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Back, true, MainViewModel.InputSource.HidReader);
            Assert.True(onboardingVm.HasButtonTested);
            Assert.Equal("已按下: 返回键", onboardingVm.LastPressedButtonName);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void DeviceSwitching_UpdatesActiveRemoteAndSyncsMapping()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-mvm-switch-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var xiaomi = new RemoteDevice
            {
                Id = "DEV_XIAOMI",
                Name = "Xiaomi Remote",
                BluetoothAddress = 0xA4C138123456,
            };
            var g9n9n = new RemoteDevice
            {
                Id = "DEV_G9N9N",
                Name = "Chromecast Remote",
                BluetoothAddress = 0x4754514C6FCC,
            };
            config.Current.Devices.Add(xiaomi);
            config.Current.Devices.Add(g9n9n);
            config.Current.SelectedDeviceId = xiaomi.Id;

            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = xiaomi.BluetoothAddress,
                ConnectedDeviceName = xiaomi.Name
            };

            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            // Initially Xiaomi is selected
            Assert.Equal(xiaomi.Id, config.Current.SelectedDeviceId);
            Assert.Equal(xiaomi.Id, vm.MappingVm.SelectedDevice?.Id);

            // Now switch to G9N9N
            bt.ConnectedDeviceAddress = g9n9n.BluetoothAddress;
            bt.ConnectedDeviceName = g9n9n.Name;
            bt.RaiseConnectionStatusChanged(true, g9n9n.Name);

            // SelectedDeviceId should automatically update to G9N9N
            Assert.Equal(g9n9n.Id, config.Current.SelectedDeviceId);
            Assert.Equal(g9n9n.Id, vm.MappingVm.SelectedDevice?.Id);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
    [Fact]
    public void SameModelButtonsMapIndependentlyAndLosingVoiceKeyCannotStopTheOwner()
    {
        string path = Path.Combine(Path.GetTempPath(), $"multi-remote-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bluetooth = new TestBluetoothManager();
            var actions = new List<string?>();
            foreach (ulong id in new ulong[] { 1, 2, 3 })
            {
                var device = new RemoteDevice
                {
                    Id = id.ToString(), BluetoothAddress = id, Name = "Chromecast Remote",
                    ModelType = RemoteModelType.GoogleG9N9N,
                    VoiceButtonMode = G9N9NVoiceButtonMode.HoldToTalk,
                    Mappings = [new ButtonMapping { Button = RemoteButton.Ok, SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = $"remote-{id}" } }]
                };
                config.Current.Devices.Add(device);
                bluetooth.ReadyAddresses.Add(id);
            }
            config.Current.InputTool.TriggerMode = VoiceTriggerMode.ClickToToggle;
            using var vm = new MainViewModel(config, bluetooth, action => actions.Add(action.Text));

            vm.HandleDeviceButton(1, RemoteButton.Voice, true);
            vm.HandleDeviceButton(2, RemoteButton.Voice, true);
            vm.HandleDeviceButton(2, RemoteButton.Voice, false);
            Assert.Equal(1UL, bluetooth.VoiceDeviceAddress);
            foreach (ulong address in bluetooth.ReadyAddresses)
                vm.HandleDeviceButton(address, RemoteButton.Ok, true);
            foreach (ulong address in bluetooth.ReadyAddresses)
                vm.HandleDeviceButton(address, RemoteButton.Ok, false);
            Assert.Equal(new[] { "remote-1", "remote-2", "remote-3" }, actions);

            vm.HandleDeviceButton(1, RemoteButton.Voice, false);
            vm.HandleDeviceButton(3, RemoteButton.Voice, true);
            Assert.Equal(3UL, bluetooth.VoiceDeviceAddress);
            Assert.Equal(2, bluetooth.StartVoiceSessionCount);
            Assert.Equal(1, bluetooth.StopVoiceSessionCount);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void XiaomiRC003_MappedNavigationKeysExecute_WhileDirectPassthroughSkipsSyntheticActions()
    {
        string path = Path.Combine(Path.GetTempPath(), $"xiaomi-custom-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bluetooth = new TestBluetoothManager();
            var executedActions = new List<ButtonAction>();

            var xiaomi = new RemoteDevice
            {
                Id = "xiaomi_rc003",
                BluetoothAddress = 0x112233445566,
                Name = "Xiaomi Bluetooth Remote 2 Pro",
                ModelType = RemoteModelType.XiaomiRC003,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Left,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.CustomShortcut, Shortcut = "Ctrl+Left" }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Right,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Ok,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ReturnKey },
                        LongPress = new ConfiguredButtonAction { Action = ButtonAction.CommandReturn }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Home,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TaskView }
                    }
                ]
            };
            config.Current.Devices.Add(xiaomi);
            bluetooth.ReadyAddresses.Add(xiaomi.BluetoothAddress);

            var directKeys = new List<(ushort Vk, bool IsUp)>();
            using var vm = new MainViewModel(config, bluetooth, action => executedActions.Add(action.Action))
            {
                SendDirectPassthroughKeyForTest = (vk, isUp) => { directKeys.Add((vk, isUp)); return true; }
            };

            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Left, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Left, false);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Right, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Right, false);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Ok, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Ok, false);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, false);

            // Mapped keys execute normally under unified per-device ownership; DirectPassthrough emits
            // only the configured key state, never a mapped action.
            Assert.Equal([ButtonAction.CustomShortcut, ButtonAction.ReturnKey, ButtonAction.TaskView], executedActions);
            Assert.Equal([((ushort)0x27, false), ((ushort)0x27, true)], directKeys);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void DirectPassthrough_EmitsConfiguredKeyCodeForOk_AndIgnoresUnsupportedButtons()
    {
        string path = Path.Combine(Path.GetTempPath(), $"xiaomi-passthrough-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bluetooth = new TestBluetoothManager();
            var executedActions = new List<ButtonAction>();
            var directKeys = new List<(ushort Vk, bool IsUp)>();

            var xiaomi = new RemoteDevice
            {
                Id = "xiaomi_passthrough",
                BluetoothAddress = 0x1122334455AA,
                Name = "Xiaomi Bluetooth Remote 2 Pro",
                ModelType = RemoteModelType.XiaomiRC003,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Ok,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Back,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough, PassthroughUsage = 0x2C }
                    }
                ]
            };
            config.Current.Devices.Add(xiaomi);
            bluetooth.ReadyAddresses.Add(xiaomi.BluetoothAddress);

            using var vm = new MainViewModel(config, bluetooth, action => executedActions.Add(action.Action))
            {
                SendDirectPassthroughKeyForTest = (vk, isUp) => { directKeys.Add((vk, isUp)); return true; }
            };

            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Ok, true);
            // A keyboard that comes online during the hold must not take over the release.
            vm.IsAdministratorForTest = () => true;
            vm.UsbKeyboardForTest = new FakeUsbKeyboardSender();
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Ok, false);
            // Back is not one of the five passthrough buttons: its DirectPassthrough config has no effect.
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Back, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Back, false);
            // Native fallback channels (RawInput / HidReader) must NOT emit synthetic direct passthrough keys
            // because Windows already received the native HID keystroke.
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Ok, true, MainViewModel.InputSource.RawInput);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Ok, false, MainViewModel.InputSource.RawInput);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Ok, true, MainViewModel.InputSource.HidReader);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Ok, false, MainViewModel.InputSource.HidReader);

            Assert.Equal([((ushort)0x20, false), ((ushort)0x20, true)], directKeys); // VK_SPACE
            Assert.Empty(executedActions);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private sealed class ControlledClock
    {
        private readonly List<(long Deadline, long Id, Action Callback)> _timers = [];
        private long _nextId;
        public long Now { get; private set; }

        public Action Schedule(int delayMs, Action callback)
        {
            long id = ++_nextId;
            _timers.Add((Now + delayMs, id, callback));
            return () => _timers.RemoveAll(item => item.Id == id);
        }

        public void AdvanceTo(long targetMs)
        {
            while (true)
            {
                int nextIdx = -1;
                long earliest = long.MaxValue;
                for (int i = 0; i < _timers.Count; i++)
                {
                    if (_timers[i].Deadline <= targetMs && _timers[i].Deadline < earliest)
                    {
                        earliest = _timers[i].Deadline;
                        nextIdx = i;
                    }
                }
                if (nextIdx < 0) break;

                var item = _timers[nextIdx];
                _timers.RemoveAt(nextIdx);
                Now = item.Deadline;
                item.Callback();
            }
            Now = targetMs;
        }
    }

    [Fact]
    public void GoogleG9N9N_DirectionalKey_ExecutesShortcutNormally()
    {
        string path = Path.Combine(Path.GetTempPath(), $"g9n9n-dpad-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bluetooth = new TestBluetoothManager();
            var executedActions = new List<ButtonAction>();

            var g9n9n = new RemoteDevice
            {
                Id = "g9n9n",
                BluetoothAddress = 0x4754514C6FCC,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Left,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ArrowLeft }
                    }
                ]
            };
            config.Current.Devices.Add(g9n9n);
            bluetooth.ReadyAddresses.Add(g9n9n.BluetoothAddress);

            using var vm = new MainViewModel(config, bluetooth, action => executedActions.Add(action.Action));

            vm.HandleDeviceButton(g9n9n.BluetoothAddress, RemoteButton.Left, true);
            vm.HandleDeviceButton(g9n9n.BluetoothAddress, RemoteButton.Left, false);

            // G9N9N does not deliver native Windows keyboard arrow keys, so synthetic injection is required
            Assert.Equal(new[] { ButtonAction.ArrowLeft }, executedActions);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void CrossDevice_StaleVoiceSessionEnded_DoesNotCancelActiveRemoteSession()
    {
        string path = Path.Combine(Path.GetTempPath(), $"cross-voice-end-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong remoteA = 0x111111111111;
            const ulong remoteB = 0x222222222222;
            bt.ReadyAddresses.Add(remoteA);
            bt.ReadyAddresses.Add(remoteB);
            config.Current.Devices.Add(new RemoteDevice { Id = "A", BluetoothAddress = remoteA, Name = "Remote A" });
            config.Current.Devices.Add(new RemoteDevice { Id = "B", BluetoothAddress = remoteB, Name = "Remote B" });

            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            bt.RaiseVoiceSessionStarted(remoteB);
            Assert.True(vm.IsVoiceActive);

            // Spurious or delayed end notification for Remote A must NOT cancel Remote B
            bt.RaiseVoiceSessionEnded(remoteA);
            Assert.True(vm.IsVoiceActive);

            // Matching end for Remote B terminates it cleanly
            bt.RaiseVoiceSessionEnded(remoteB);
            Assert.False(vm.IsVoiceActive);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void SingleRemoteDisconnect_WhileAnotherRemainsConnected_PreservesOtherRemoteVoiceSession()
    {
        string path = Path.Combine(Path.GetTempPath(), $"single-disc-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = 0x222222222222,
                ConnectedDeviceName = "Remote B"
            };
            const ulong remoteA = 0x111111111111;
            const ulong remoteB = 0x222222222222;
            bt.ReadyAddresses.Add(remoteA);
            bt.ReadyAddresses.Add(remoteB);
            config.Current.Devices.Add(new RemoteDevice { Id = "A", BluetoothAddress = remoteA, Name = "Remote A" });
            config.Current.Devices.Add(new RemoteDevice { Id = "B", BluetoothAddress = remoteB, Name = "Remote B" });

            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };
            bt.RaiseVoiceSessionStarted(remoteB);
            Assert.True(vm.IsVoiceActive);

            bt.ReadyAddresses.Remove(remoteA);
            bt.RaiseConnectionStatusChanged(false, "Remote A", remoteA);

            Assert.True(vm.IsConnected);
            Assert.True(vm.IsVoiceActive);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void OrdinaryButtonCapture_TracksDecodedInputPerConnection()
    {
        string path = Path.Combine(Path.GetTempPath(), $"button-capture-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var first = new RemoteDevice { Id = "A", BluetoothAddress = 0x111111111111 };
            var second = new RemoteDevice { Id = "B", BluetoothAddress = 0x222222222222 };
            config.Current.Devices.AddRange([first, second]);
            using var bluetooth = new TestBluetoothManager { IsConnected = true };
            bluetooth.ReadyAddresses.UnionWith([first.BluetoothAddress, second.BluetoothAddress]);
            using var vm = new MainViewModel(config, bluetooth, _ => { });

            Assert.Equal(OrdinaryButtonCaptureStatus.Unverified, first.OrdinaryButtonCapture);
            Assert.Equal(OrdinaryButtonCaptureStatus.Unverified, second.OrdinaryButtonCapture);

            vm.HandleDeviceButton(first.BluetoothAddress, RemoteButton.Left, true, MainViewModel.InputSource.HidReader);
            Assert.Equal(OrdinaryButtonCaptureStatus.Decoded, first.OrdinaryButtonCapture);
            Assert.Contains("标准输入", first.OrdinaryButtonCaptureSummary);

            vm.HandleDeviceButton(first.BluetoothAddress, RemoteButton.Left, true, MainViewModel.InputSource.WudfTap);
            vm.HandleDeviceButton(first.BluetoothAddress, RemoteButton.Ok, true, MainViewModel.InputSource.RawInput);
            Assert.Contains("Frida", first.OrdinaryButtonCaptureSummary);
            Assert.Equal(OrdinaryButtonCaptureSource.RawInput | OrdinaryButtonCaptureSource.DirectHid |
                OrdinaryButtonCaptureSource.WudfTap, first.OrdinaryButtonCaptureSources);

            vm.HandleDeviceButton(second.BluetoothAddress, RemoteButton.Ok, true, MainViewModel.InputSource.WudfTap);
            bluetooth.ReadyAddresses.Remove(first.BluetoothAddress);
            bluetooth.RaiseConnectionStatusChanged(false, first.Name, first.BluetoothAddress);
            Assert.Equal(OrdinaryButtonCaptureStatus.Unverified, first.OrdinaryButtonCapture);
            Assert.Equal(OrdinaryButtonCaptureSource.None, first.OrdinaryButtonCaptureSources);
            Assert.Equal(OrdinaryButtonCaptureStatus.Decoded, second.OrdinaryButtonCapture);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void VoiceButtonPressed_WithDeviceAddress_ReachesOnboardingWithoutActiveVoiceStream()
    {
        string path = Path.Combine(Path.GetTempPath(), $"voice-btn-onb-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, VoiceDeviceAddress = 0 };
            const ulong remoteB = 0x222222222222;
            var devB = new RemoteDevice { Id = "B", BluetoothAddress = remoteB, Name = "Remote B" };
            config.Current.Devices.Add(devB);

            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };
            using var onboarding = new OnboardingViewModel(config, bt, WizardMode.DeviceOnly)
            {
                SelectedDevice = devB,
                CurrentStep = 2
            };
            vm.ActiveOnboardingVm = onboarding;

            bt.RaiseVoiceButtonPressed(remoteB);

            Assert.False(onboarding.HasButtonTested);
            Assert.Contains("已识别语音键", onboarding.LastPressedButtonName);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void OnboardingConnectionChanged_IgnoresUnrelatedRemoteStatus()
    {
        string path = Path.Combine(Path.GetTempPath(), $"onb-filter-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager();
            var devB = new RemoteDevice { Id = "B", BluetoothAddress = 0x222222222222, Name = "Remote B" };
            using var onboarding = new OnboardingViewModel(config, bt, WizardMode.DeviceOnly)
            {
                SelectedDevice = devB
            };

            bt.RaiseConnectionStatusChanged(false, "Remote A", 0x111111111111);
            Assert.DoesNotContain("Remote A", onboarding.DeviceConnectionStatus);

            bt.ReadyAddresses.Add(devB.BluetoothAddress);
            bt.RaiseConnectionStatusChanged(true, "Remote B", devB.BluetoothAddress);
            Assert.True(onboarding.IsDeviceConnected);
            Assert.Contains("Remote B", onboarding.DeviceConnectionStatus);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MultiRemoteBluetoothManager_DisposeIsIdempotentAndRemoveDeviceSafe()
    {
        var manager = new RemoteBuddy.Platform.Windows.Bluetooth.MultiRemoteBluetoothManager();
        manager.RemoveDevice(0x112233445566);
        manager.Dispose();
        manager.Dispose();
        // SetDeviceVoiceSettings after Dispose must not re-populate state or throw
        manager.SetDeviceVoiceSettings(new RemoteDevice { Id = "X", BluetoothAddress = 0x112233445566 });
        Assert.Empty(manager.ConnectedDeviceAddresses);
    }

    [Fact]
    public void HandleDeviceButton_DualStreamShortClickInterleave_ExecutesOnlyOnce()
    {
        string path = Path.Combine(Path.GetTempPath(), $"dedup-interleave-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            var executed = new List<string?>();
            var device = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Home,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "home" }
                    }
                ]
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Text));
            vm.HandleDeviceButton(addr, RemoteButton.Home, true, MainViewModel.InputSource.RawInput);
            vm.HandleDeviceButton(addr, RemoteButton.Home, false, MainViewModel.InputSource.RawInput);
            vm.HandleDeviceButton(addr, RemoteButton.Home, true, MainViewModel.InputSource.WudfTap);
            vm.HandleDeviceButton(addr, RemoteButton.Home, false, MainViewModel.InputSource.WudfTap);

            Assert.Equal(["home"], executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void HandleDeviceButton_CrossButtonInterleave_DedupsBothButtonsWithoutClobbering()
    {
        string path = Path.Combine(Path.GetTempPath(), $"dedup-crossbtn-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            var executed = new List<string?>();
            var device = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Home,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "home" }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Back,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "back" }
                    }
                ]
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Text));
            vm.HandleDeviceButton(addr, RemoteButton.Home, true, MainViewModel.InputSource.RawInput);
            vm.HandleDeviceButton(addr, RemoteButton.Back, true, MainViewModel.InputSource.RawInput);
            vm.HandleDeviceButton(addr, RemoteButton.Home, true, MainViewModel.InputSource.WudfTap);

            Assert.Equal(["home", "back"], executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HandleDeviceButton_FastDoubleClickAcceptsReleaseFromEitherSource(bool releasesFromDifferentSources)
    {
        string path = Path.Combine(Path.GetTempPath(), $"dedup-dbl-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            var executed = new List<string?>();
            var device = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Home,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "home-single" },
                        DoubleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "home-double" }
                    }
                ]
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Text));
            vm.HandleDeviceButton(addr, RemoteButton.Home, true, MainViewModel.InputSource.Direct);
            vm.HandleDeviceButton(addr, RemoteButton.Home, false, MainViewModel.InputSource.Direct);
            vm.HandleDeviceButton(addr, RemoteButton.Home, true, MainViewModel.InputSource.Direct);
            var releaseSource = releasesFromDifferentSources ? MainViewModel.InputSource.RawInput : MainViewModel.InputSource.Direct;
            vm.HandleDeviceButton(addr, RemoteButton.Home, false, releaseSource);

            Assert.Equal(["home-double"], executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void AudioOutputFailed_RaisesWarningBanner_AndVoiceSessionStartedClearsIt()
    {
        string path = Path.Combine(Path.GetTempPath(), $"banner-audio-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 0x112233445566 };
            bt.ReadyAddresses.Add(bt.ConnectedDeviceAddress);
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            Assert.False(vm.HasWarningBanner);
            bt.RaiseAudioOutputFailed(bt.ConnectedDeviceAddress, "CABLE Input unavailable");

            Assert.True(vm.HasWarningBanner);
            Assert.Contains("CABLE Input unavailable", vm.WarningBannerMessage);
            Assert.Equal("查看驱动", vm.WarningBannerActionText);

            bt.RaiseVoiceSessionStarted(bt.ConnectedDeviceAddress);
            Assert.False(vm.HasWarningBanner);
            Assert.Equal(string.Empty, vm.WarningBannerMessage);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void VoiceAudioInactivityTimedOut_RecordsFailureFeedback()
    {
        string path = Path.Combine(Path.GetTempPath(), $"voice-timeout-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 0x112233445566 };
            bt.ReadyAddresses.Add(bt.ConnectedDeviceAddress);
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            bt.RaiseVoiceAudioInactivityTimedOut(bt.ConnectedDeviceAddress);

            Assert.NotNull(vm.ActionFeedbackCenter.CurrentPresentation);
            Assert.Equal(ActionFeedbackKind.Failure, vm.ActionFeedbackCenter.CurrentPresentation.Kind);
            Assert.Contains(AppLocalization.Get("Feedback_VoiceInput"), vm.ActionFeedbackCenter.CurrentPresentation.Title);
            Assert.Equal(AppLocalization.Get("Feedback_Voice_AudioInactivityTimeout"), vm.ActionFeedbackCenter.CurrentPresentation.Message);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            await Task.Delay(10);
        }
        Assert.True(condition(), "Timed out waiting for asynchronous condition.");
    }

    [Fact]
    public void DevicesVmRemoveDevice_SynchronizesMappingViewModelViaDevicesChanged()
    {
        string path = Path.Combine(Path.GetTempPath(), $"sync-rm-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev1 = new RemoteDevice { Id = "dev1", Name = "First", BluetoothAddress = 0x1111, ModelType = RemoteModelType.XiaomiRC003 };
            var dev2 = new RemoteDevice { Id = "dev2", Name = "Second", BluetoothAddress = 0x2222, ModelType = RemoteModelType.GoogleG9N9N };
            config.Current.Devices.AddRange([dev1, dev2]);
            config.Current.SelectedDeviceId = dev1.Id;

            var bt = new TestBluetoothManager();
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };
            Assert.Equal(2, vm.MappingVm.Devices.Count);
            Assert.Equal("dev1", vm.MappingVm.SelectedDevice?.Id);

            vm.DevicesVm.RemoveDevice(dev1);

            Assert.Single(vm.MappingVm.Devices);
            Assert.Equal("dev2", vm.MappingVm.SelectedDevice?.Id);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MappingPageActiveForeground_XiaomiHomePress_ShowsFeedbackWithoutExecutingWinTab()
    {
        string path = Path.Combine(Path.GetTempPath(), $"mapping-suppress-active-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var xiaomi = new RemoteDevice
            {
                Id = "xiaomi_rc003",
                BluetoothAddress = 0xC05D39F86E0C,
                Name = "MI RC",
                ModelType = RemoteModelType.XiaomiRC003,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.XiaomiRC003)
            };
            config.Current.Devices.Add(xiaomi);
            config.Current.SelectedDeviceId = xiaomi.Id;

            var bt = new TestBluetoothManager();
            bt.ReadyAddresses.Add(xiaomi.BluetoothAddress);

            var executed = new List<ButtonAction>();
            using var vm = new MainViewModel(config, bt, action => executed.Add(action.Action));
            vm.IsMainWindowActive = true;
            vm.Navigate("Mapping");

            var animatedButtons = new List<RemoteButton>();
            vm.MappingVm.HardwareButtonPressed += button => animatedButtons.Add(button);

            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, false);

            Assert.Equal([RemoteButton.Home], animatedButtons);
            Assert.Equal(RemoteButton.Home, vm.MappingVm.SelectedMapping?.Button);
            Assert.Empty(executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MappingPageWindowInactive_XiaomiHomePress_ExecutesMappedShortcut()
    {
        string path = Path.Combine(Path.GetTempPath(), $"mapping-suppress-inactive-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var xiaomi = new RemoteDevice
            {
                Id = "xiaomi_rc003",
                BluetoothAddress = 0xC05D39F86E0C,
                Name = "MI RC",
                ModelType = RemoteModelType.XiaomiRC003,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.XiaomiRC003)
            };
            config.Current.Devices.Add(xiaomi);
            config.Current.SelectedDeviceId = xiaomi.Id;

            var bt = new TestBluetoothManager();
            bt.ReadyAddresses.Add(xiaomi.BluetoothAddress);

            var executed = new List<ButtonAction>();
            using var vm = new MainViewModel(config, bt, action => executed.Add(action.Action));
            vm.IsMainWindowActive = false;
            vm.Navigate("Mapping");

            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, false);

            Assert.Equal([ButtonAction.TaskView], executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData("CommonPhrases")]
    [InlineData("Devices")]
    [InlineData("Mapping")]
    public void ModalConfirmationOpen_SuppressesMappedButtonsAcrossPagesAndResumesCleanly(string pageName)
    {
        string path = Path.Combine(Path.GetTempPath(), $"modal-suppress-{pageName}-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var xiaomi = new RemoteDevice
            {
                Id = "xiaomi_rc003",
                BluetoothAddress = 0xC05D39F86E0C,
                Name = "MI RC",
                ModelType = RemoteModelType.XiaomiRC003,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.XiaomiRC003)
            };
            config.Current.Devices.Add(xiaomi);
            config.Current.SelectedDeviceId = xiaomi.Id;

            var bt = new TestBluetoothManager();
            bt.ReadyAddresses.Add(xiaomi.BluetoothAddress);

            var executed = new List<ButtonAction>();
            using var vm = new MainViewModel(config, bt, action => executed.Add(action.Action));
            vm.IsMainWindowActive = false;
            vm.Navigate(pageName);
            vm.IsModalConfirmationOpen = true;

            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, false);
            Assert.Empty(executed);

            vm.IsModalConfirmationOpen = false;
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, false);
            Assert.Equal([ButtonAction.TaskView], executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void GeneralPageActiveForeground_XiaomiHomePress_ExecutesMappedShortcut()
    {
        string path = Path.Combine(Path.GetTempPath(), $"mapping-suppress-general-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var xiaomi = new RemoteDevice
            {
                Id = "xiaomi_rc003",
                BluetoothAddress = 0xC05D39F86E0C,
                Name = "MI RC",
                ModelType = RemoteModelType.XiaomiRC003,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.XiaomiRC003)
            };
            config.Current.Devices.Add(xiaomi);
            config.Current.SelectedDeviceId = xiaomi.Id;

            var bt = new TestBluetoothManager();
            bt.ReadyAddresses.Add(xiaomi.BluetoothAddress);

            var executed = new List<ButtonAction>();
            using var vm = new MainViewModel(config, bt, action => executed.Add(action.Action));
            vm.IsMainWindowActive = true;
            vm.Navigate("General");

            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, true);
            vm.HandleDeviceButton(xiaomi.BluetoothAddress, RemoteButton.Home, false);

            Assert.Equal([ButtonAction.TaskView], executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void CommonPhraseOverlay_ClaimsButtonsAndVoiceKeyDismissesWithoutStartingVoice()
    {
        string path = Path.Combine(Path.GetTempPath(), $"phrase-overlay-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            var g9 = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Back,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "leaked-back" }
                    }
                ]
            };
            config.Current.Devices.Add(g9);
            config.Current.SelectedDeviceId = g9.Id;

            var executed = new List<string?>();
            int overlayOpened = 0;
            int overlayClosed = 0;
            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Text))
            {
                CommonPhraseInserterForTest = new FakeCommonPhraseInserter()
            };
            vm.RequestToggleCommonPhraseOverlay += (_, _) => overlayOpened++;
            vm.RequestCloseCommonPhraseOverlay += () => overlayClosed++;

            vm.ToggleCommonPhraseOverlay(addr);
            Assert.Equal(1, overlayOpened);

            // Pressing Voice dismisses the overlay without starting a voice session (including its paired release)
            vm.HandleDeviceButton(addr, RemoteButton.Voice, true);
            vm.HandleDeviceButton(addr, RemoteButton.Voice, false);
            Assert.Equal(1, overlayClosed);
            Assert.Equal(0, bt.StartVoiceSessionCount);
            Assert.Equal(0, bt.StopVoiceSessionCount);

            // Re-open overlay and press Back: must close overlay without leaking Back's mapped action
            vm.ToggleCommonPhraseOverlay(addr);
            vm.HandleDeviceButton(addr, RemoteButton.Back, true);
            vm.HandleDeviceButton(addr, RemoteButton.Back, false);
            Assert.Equal(2, overlayClosed);
            Assert.Empty(executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string phrasesPath = CommonPhraseStore.ResolveDefaultPathForConfigDirectory(path);
            if (File.Exists(phrasesPath)) File.Delete(phrasesPath);
        }
    }

    [Fact]
    public void CommonPhraseOverlay_AnyNonPanelButtonDismissesWithoutExecutingMapping()
    {
        string path = Path.Combine(Path.GetTempPath(), $"phrase-dismiss-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x961B5CF862EB;
            bt.ReadyAddresses.Add(addr);
            var g10s = new RemoteDevice
            {
                Id = "g10s",
                BluetoothAddress = addr,
                Name = "G10S",
                ModelType = RemoteModelType.G10SProBT,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.PlayPause,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "leaked-playpause" }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Back,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "leaked-back" }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Power,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "leaked-power" }
                    }
                ]
            };
            config.Current.Devices.Add(g10s);
            config.Current.SelectedDeviceId = g10s.Id;

            var executed = new List<string?>();
            int overlayClosed = 0;
            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Text))
            {
                CommonPhraseInserterForTest = new FakeCommonPhraseInserter()
            };
            vm.RequestCloseCommonPhraseOverlay += () => overlayClosed++;

            // Any button outside the panel (PlayPause) closes the overlay without leaking its mapping
            vm.ToggleCommonPhraseOverlay(addr);
            vm.HandleDeviceButton(addr, RemoteButton.PlayPause, true);
            vm.HandleDeviceButton(addr, RemoteButton.PlayPause, false);
            Assert.Equal(1, overlayClosed);
            Assert.Empty(executed);

            // Back and Power always close the overlay too
            vm.ToggleCommonPhraseOverlay(addr);
            vm.HandleDeviceButton(addr, RemoteButton.Back, true);
            vm.HandleDeviceButton(addr, RemoteButton.Back, false);
            Assert.Equal(2, overlayClosed);

            vm.ToggleCommonPhraseOverlay(addr);
            vm.HandleDeviceButton(addr, RemoteButton.Power, true);
            vm.HandleDeviceButton(addr, RemoteButton.Power, false);
            Assert.Equal(3, overlayClosed);
            Assert.Empty(executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string phrasesPath = CommonPhraseStore.ResolveDefaultPathForConfigDirectory(path);
            if (File.Exists(phrasesPath)) File.Delete(phrasesPath);
        }
    }

    [Fact]
    public void CommonPhraseOverlay_InsertingSameButtonTwice_DoesNotSwallowSecondPress()
    {
        string path = Path.Combine(Path.GetTempPath(), $"phrase-repeat-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Up,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "leaked-up" }
                    }
                ]
            });

            var inserter = new FakeCommonPhraseInserter();
            var leaked = new List<string?>();
            int overlayOpened = 0;
            int overlayClosed = 0;
            using var vm = new MainViewModel(config, bt, a => leaked.Add(a.Text))
            {
                CommonPhraseInserterForTest = inserter
            };
            vm.RequestToggleCommonPhraseOverlay += (_, _) => overlayOpened++;
            vm.RequestCloseCommonPhraseOverlay += () => overlayClosed++;

            // 1. Open overlay, press Up (closes immediately on keyDown & inserts), then release Up
            vm.ToggleCommonPhraseOverlay(addr);
            vm.HandleDeviceButton(addr, RemoteButton.Up, true);
            vm.HandleDeviceButton(addr, RemoteButton.Up, false);
            Assert.Equal(1, overlayClosed);
            Assert.Empty(leaked);

            // 2. Re-open overlay and press Up again: first press must insert immediately
            vm.ToggleCommonPhraseOverlay(addr);
            vm.HandleDeviceButton(addr, RemoteButton.Up, true);
            vm.HandleDeviceButton(addr, RemoteButton.Up, false);

            Assert.Equal(2, overlayOpened);
            Assert.Equal(2, overlayClosed);
            Assert.Equal(["解释清楚一点", "解释清楚一点"], inserter.InsertedTexts);
            Assert.Empty(leaked);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string phrasesPath = CommonPhraseStore.ResolveDefaultPathForConfigDirectory(path);
            if (File.Exists(phrasesPath)) File.Delete(phrasesPath);
        }
    }

    [Fact]
    public void ShortcutWheelOverlay_ExecutesSlotActionAndDismissesOnBackOrNonSlotButton()
    {
        string path = Path.Combine(Path.GetTempPath(), $"wheel-overlay-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            var g9 = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Back,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "leaked-back" }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.PlayPause,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "leaked-playpause" }
                    }
                ]
            };
            g9.SetWheelAction(RemoteButton.Up, new ConfiguredButtonAction { Action = ButtonAction.Copy });
            config.Current.Devices.Add(g9);
            config.Current.SelectedDeviceId = g9.Id;

            var executed = new List<ConfiguredButtonAction>();
            int overlayOpened = 0;
            int overlayClosed = 0;
            using var vm = new MainViewModel(config, bt, a => executed.Add(a))
            {
                CommonPhraseInserterForTest = new FakeCommonPhraseInserter()
            };
            vm.RequestToggleShortcutWheelOverlay += (_, _) => overlayOpened++;
            vm.RequestCloseShortcutWheelOverlay += () => overlayClosed++;

            vm.ToggleShortcutWheelOverlay(addr);
            Assert.Equal(1, overlayOpened);
            Assert.Equal(0, overlayClosed);

            // A wheel slot runs its wheel action and closes the overlay (including the release).
            vm.HandleDeviceButton(addr, RemoteButton.Up, true);
            vm.HandleDeviceButton(addr, RemoteButton.Up, false);
            Assert.Equal(1, overlayClosed);
            Assert.Equal(ButtonAction.Copy, Assert.Single(executed).Action);

            // A non-slot button closes the overlay without executing its mapped action.
            executed.Clear();
            vm.ToggleShortcutWheelOverlay(addr);
            Assert.Equal(2, overlayOpened);
            vm.HandleDeviceButton(addr, RemoteButton.PlayPause, true);
            vm.HandleDeviceButton(addr, RemoteButton.PlayPause, false);
            Assert.Equal(2, overlayClosed);
            Assert.Empty(executed);

            // Back always closes the overlay.
            vm.ToggleShortcutWheelOverlay(addr);
            vm.HandleDeviceButton(addr, RemoteButton.Back, true);
            vm.HandleDeviceButton(addr, RemoteButton.Back, false);
            Assert.Equal(3, overlayClosed);
            Assert.Empty(executed);

            // Toggling the overlay action again closes it.
            vm.ToggleShortcutWheelOverlay(addr);
            Assert.Equal(4, overlayOpened);
            vm.ToggleShortcutWheelOverlay(addr);
            Assert.Equal(4, overlayClosed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string phrasesPath = CommonPhraseStore.ResolveDefaultPathForConfigDirectory(path);
            if (File.Exists(phrasesPath)) File.Delete(phrasesPath);
        }
    }

    [Fact]
    public void ShortcutWheelOverlay_RequiresLiveOwnerDisplayedActionAndActiveTarget()
    {
        var directory = Directory.CreateTempSubdirectory("rb-wheel-");
        try
        {
            var config = new ConfigService(Path.Combine(directory.FullName, "settings.json"));
            const ulong address = 0x4754514C6FCC;
            var owner = new RemoteDevice { Id = "owner", BluetoothAddress = address, ModelType = RemoteModelType.GoogleG9N9N };
            var other = new RemoteDevice { Id = "other", BluetoothAddress = address + 1, ModelType = RemoteModelType.T1Remote };
            config.Current.Devices.Add(owner);
            config.Current.Devices.Add(other);
            config.Current.SelectedDeviceId = other.Id;
            var target = new FakeCommonPhraseInserter();
            var executed = new List<ConfiguredButtonAction>();
            using var vm = new MainViewModel(config, new TestBluetoothManager(), executed.Add)
            {
                CommonPhraseInserterForTest = target
            };
            vm.ToggleShortcutWheelOverlay(address);
            target.TargetActive = false;
            vm.ExecuteShortcutWheelButton(RemoteButton.Up);
            target.TargetActive = true;
            vm.ExecuteShortcutWheelButton(RemoteButton.Up);
            Assert.Empty(executed);

            vm.ToggleShortcutWheelOverlay(address);
            owner.SetWheelAction(RemoteButton.Up, new ConfiguredButtonAction { Action = ButtonAction.Copy });
            vm.ExecuteShortcutWheelButton(RemoteButton.Up);
            Assert.Empty(executed);

            vm.ToggleShortcutWheelOverlay(address);
            vm.ExecuteShortcutWheelButton(other.BluetoothAddress, RemoteButton.Up);
            vm.ExecuteShortcutWheelButton(RemoteButton.Up);
            Assert.Equal(ButtonAction.Copy, Assert.Single(executed).Action);

            vm.ToggleShortcutWheelOverlay(address);
            config.Current.Devices.Remove(owner);
            vm.ExecuteShortcutWheelButton(RemoteButton.Up);
            vm.ToggleShortcutWheelOverlay(address);
            vm.ExecuteShortcutWheelButton(RemoteButton.Up);
            Assert.Single(executed);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void CloseShortcutWheelOverlay_WhenAlreadyClosed_DoesNotClearCommonPhraseTarget()
    {
        string path = Path.Combine(Path.GetTempPath(), $"wheel-target-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            var g9 = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };
            config.Current.Devices.Add(g9);
            config.Current.SelectedDeviceId = g9.Id;

            var inserter = new FakeCommonPhraseInserter();
            using var vm = new MainViewModel(config, bt)
            {
                CommonPhraseInserterForTest = inserter
            };

            vm.ToggleCommonPhraseOverlay(addr);
            nint capturedTarget = vm.CommonPhraseTargetWindowHandle;
            Assert.NotEqual(0, capturedTarget);

            // A stale close callback from the inactive shortcut wheel overlay must not wipe the active phrase target.
            vm.CloseShortcutWheelOverlay();
            Assert.Equal(capturedTarget, vm.CommonPhraseTargetWindowHandle);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string phrasesPath = CommonPhraseStore.ResolveDefaultPathForConfigDirectory(path);
            if (File.Exists(phrasesPath)) File.Delete(phrasesPath);
        }
    }

    [Fact]
    public void CommonPhraseOverlay_MultiLinePhrase_InsertsFullTextWithoutSplittingEnter()
    {
        string path = Path.Combine(Path.GetTempPath(), $"phrase-multiline-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N
            });

            var inserter = new FakeCommonPhraseInserter();
            using var vm = new MainViewModel(config, bt)
            {
                CommonPhraseInserterForTest = inserter
            };

            string multiLineId = vm.CommonPhraseStore.SavePhrase(
                new CommonPhrase { Label = "两行", Text = "第一行\n第二行" },
                null);
            vm.CommonPhraseStore.Assign(RemoteButton.Up, multiLineId);

            vm.ToggleCommonPhraseOverlay(addr);
            vm.HandleDeviceButton(addr, RemoteButton.Up, true);
            vm.HandleDeviceButton(addr, RemoteButton.Up, false);

            Assert.Equal(["第一行\n第二行"], inserter.InsertedTexts);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string phrasesPath = CommonPhraseStore.ResolveDefaultPathForConfigDirectory(path);
            if (File.Exists(phrasesPath)) File.Delete(phrasesPath);
        }
    }

    [Fact]
    public void CommonPhraseOverlay_TargetWindowChanges_ClosesOverlayAndCancelsInsertion()
    {
        string path = Path.Combine(Path.GetTempPath(), $"phrase-target-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N
            });

            var inserter = new FakeCommonPhraseInserter();
            int overlayOpened = 0;
            int overlayClosed = 0;
            using var vm = new MainViewModel(config, bt)
            {
                CommonPhraseInserterForTest = inserter
            };
            vm.RequestToggleCommonPhraseOverlay += (_, _) => overlayOpened++;
            vm.RequestCloseCommonPhraseOverlay += () => overlayClosed++;

            // With no valid external target, opening overlay is skipped
            inserter.CapturedTarget = null;
            vm.ToggleCommonPhraseOverlay(addr);
            Assert.Equal(0, overlayOpened);

            // Open targeting editor window A, then switch foreground to chat window B before pressing phrase key
            inserter.CapturedTarget = new CommonPhraseTarget(new nint(0x1111), 101, new nint(0x2222), "1");
            inserter.TargetActive = true;
            vm.ToggleCommonPhraseOverlay(addr);
            Assert.Equal(1, overlayOpened);

            inserter.TargetActive = false;
            vm.HandleDeviceButton(addr, RemoteButton.Up, true);
            vm.HandleDeviceButton(addr, RemoteButton.Up, false);

            Assert.Equal(1, overlayClosed);
            Assert.Empty(inserter.InsertedTexts);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string phrasesPath = CommonPhraseStore.ResolveDefaultPathForConfigDirectory(path);
            if (File.Exists(phrasesPath)) File.Delete(phrasesPath);
        }
    }

    [Fact]
    public void CommonPhraseOverlay_XiaomiRemote_ClaimsDpadAndExtraButtons()
    {
        string path = Path.Combine(Path.GetTempPath(), $"phrase-xiaomi-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0xC05D39F86E0C;
            bt.ReadyAddresses.Add(addr);
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "mi",
                BluetoothAddress = addr,
                Name = "MI RC",
                ModelType = RemoteModelType.XiaomiRC003
            });

            var inserter = new FakeCommonPhraseInserter();
            int overlayClosed = 0;
            using var vm = new MainViewModel(config, bt)
            {
                CommonPhraseInserterForTest = inserter
            };
            vm.RequestCloseCommonPhraseOverlay += () => overlayClosed++;

            // D-pad OK is intercepted by the hook and inserted like any other phrase key
            vm.ToggleCommonPhraseOverlay(addr);
            vm.HandleDeviceButton(addr, RemoteButton.Ok, true);
            vm.HandleDeviceButton(addr, RemoteButton.Ok, false);
            Assert.Equal(1, overlayClosed);
            Assert.Single(inserter.InsertedTexts);
            Assert.Equal("好的", inserter.InsertedTexts[0]);

            overlayClosed = 0;
            vm.ToggleCommonPhraseOverlay(addr);
            vm.HandleDeviceButton(addr, RemoteButton.Menu, true);
            vm.HandleDeviceButton(addr, RemoteButton.Menu, false);
            Assert.Equal(1, overlayClosed);
            Assert.Equal(2, inserter.InsertedTexts.Count);
            Assert.Equal("总结一下", inserter.InsertedTexts[1]);

            overlayClosed = 0;
            vm.ToggleCommonPhraseOverlay(addr);
            vm.HandleDeviceButton(addr, RemoteButton.Home, true);
            vm.HandleDeviceButton(addr, RemoteButton.Home, false);
            Assert.Equal(1, overlayClosed);
            Assert.Equal(3, inserter.InsertedTexts.Count);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string phrasesPath = CommonPhraseStore.ResolveDefaultPathForConfigDirectory(path);
            if (File.Exists(phrasesPath)) File.Delete(phrasesPath);
        }
    }

    [Fact]
    public void GeneralAndSettingsViewModels_DoNotWriteConfigOnConstruction_AndStayInSync()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vm-sync-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager();
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            Assert.False(File.Exists(path));
            bool initialTray = vm.GeneralVm.MinimizeToTrayOnClose;
            Assert.Equal(initialTray, vm.SettingsVm.MinimizeToTrayOnClose);

            vm.GeneralVm.MinimizeToTrayOnClose = !initialTray;
            Assert.Equal(!initialTray, vm.SettingsVm.MinimizeToTrayOnClose);
            Assert.Equal(!initialTray, config.Current.MinimizeToTrayOnClose);

            vm.SettingsVm.MinimizeToTrayOnClose = initialTray;
            Assert.Equal(initialTray, vm.GeneralVm.MinimizeToTrayOnClose);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(@"USB\VID_8087&PID_0032\5&1A2B3C4D&0&14", true)]
    [InlineData(@"PCI\VEN_8086&DEV_51F0&SUBSYS_00908086&REV_01\3&11583659&0&A3", true)]
    [InlineData(@"USB\VID_0A12&PID_0001\'; Restart-Computer #", false)]
    [InlineData(@"USB\VID_0A12&PID_0001\$(calc)", false)]
    [InlineData(@"USB\VID_0A12\", false)]
    [InlineData("", false)]
    public void BluetoothAdapterHelper_IsValidPnpInstanceId_FiltersMetacharacters(string instanceId, bool expected)
    {
        Assert.Equal(expected, RemoteBuddy.Platform.Windows.Bluetooth.BluetoothAdapterHelper.IsValidPnpInstanceId(instanceId));
    }

    [Fact]
    public void BluetoothAdapterHelper_BuildElevationRelaunchStartInfo_SetsQuotedArgumentsForRunAs()
    {
        const string exePath = @"C:\Program Files\Remote Buddy\RemoteBuddy.App.exe";
        var draftId = Guid.Parse("11223344-5566-7788-99aa-bbccddeeff00");

        var psi = RemoteBuddy.Platform.Windows.Bluetooth.BluetoothAdapterHelper.BuildElevationRelaunchStartInfo(
            exePath,
            draftId,
            ["--minimized", "--elevation-relaunch", "--path=C:\\My Folder\\file.txt"]);

        Assert.Equal(exePath, psi.FileName);
        Assert.True(psi.UseShellExecute);
        Assert.Equal("runas", psi.Verb);
        Assert.Empty(psi.ArgumentList);
        Assert.Equal(
            "\"--elevation-relaunch\" \"--minimized\" \"--path=C:\\My Folder\\file.txt\" \"--onboarding-resume=112233445566778899aabbccddeeff00\"",
            psi.Arguments);

        string pnputil = RemoteBuddy.Platform.Windows.Bluetooth.BluetoothAdapterHelper.ResolveSystemExecutable("pnputil.exe");
        Assert.EndsWith("pnputil.exe", pnputil, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("", "\"\"")]
    [InlineData("a\"b", "\"a\\\"b\"")]
    [InlineData("C:\\Folder\\", "\"C:\\Folder\\\\\"")]
    [InlineData("a\\\"b", "\"a\\\\\\\"b\"")]
    public void BluetoothAdapterHelper_QuoteWindowsArgument_EscapesQuotesAndTrailingBackslashes(string input, string expected)
    {
        Assert.Equal(expected, RemoteBuddy.Platform.Windows.Bluetooth.BluetoothAdapterHelper.QuoteWindowsArgument(input));
    }

    [Fact]
    public void BluetoothAdapterHelper_BuildPowerShellCycleScript_CyclesPnpWithoutRestartingBthserv()
    {
        const string adapterId = @"USB\VID_8087&PID_0032\6&10525db&0&3";
        string script = RemoteBuddy.Platform.Windows.Bluetooth.BluetoothAdapterHelper.BuildPowerShellCycleScript(adapterId);

        Assert.Contains("$ErrorActionPreference = 'Stop'", script);
        int tryIdx = script.IndexOf("try {", StringComparison.Ordinal);
        int disableIdx = script.IndexOf($"Disable-PnpDevice -InstanceId '{adapterId}'", StringComparison.Ordinal);
        int catchIdx = script.IndexOf("catch { $disableErr = $_ }", StringComparison.Ordinal);
        int finallyIdx = script.IndexOf("finally {", StringComparison.Ordinal);
        int enableIdx = script.IndexOf($"Enable-PnpDevice -InstanceId '{adapterId}'", StringComparison.Ordinal);
        int rethrowIdx = script.IndexOf("if ($null -ne $disableErr) { throw $disableErr }", StringComparison.Ordinal);
        Assert.True(tryIdx >= 0 && disableIdx > tryIdx && catchIdx > disableIdx && finallyIdx > catchIdx && enableIdx > finallyIdx && rethrowIdx > enableIdx);
        Assert.DoesNotContain("Restart-Service", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("bthserv", script, StringComparison.OrdinalIgnoreCase);

        string fallbackScript = RemoteBuddy.Platform.Windows.Bluetooth.BluetoothAdapterHelper.BuildPowerShellServiceFallbackScript(adapterId);
        int fallbackEnableIdx = fallbackScript.IndexOf($"Enable-PnpDevice -InstanceId '{adapterId}' -Confirm:$false -ErrorAction SilentlyContinue", StringComparison.Ordinal);
        int fallbackRestartIdx = fallbackScript.IndexOf("Restart-Service bthserv -Force", StringComparison.Ordinal);
        Assert.True(fallbackEnableIdx >= 0 && fallbackRestartIdx > fallbackEnableIdx);
    }

    [Fact]
    public async Task MainViewModel_RecoverAfterBluetoothRestartAsync_ReconnectsReadyRemotesAndResumesAutoReconnect()
    {
        const ulong readyAddr = 0x4754514CA28D;
        const ulong offlineAddr = 0x961B5CF862EB;
        string configPath = Path.Combine(Path.GetTempPath(), $"rb-bt-recover-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(configPath);
            config.Current.Devices.Add(new RemoteDevice { Id = "ready", Name = "Chromecast Remote", BluetoothAddress = readyAddr });
            config.Current.Devices.Add(new RemoteDevice { Id = "offline", Name = "G10_REMOTE", BluetoothAddress = offlineAddr });

            var bluetooth = new TestBluetoothManager();
            bluetooth.ReadyAddresses.Add(readyAddr);

            using var vm = new MainViewModel(config, bluetooth)
            {
                IsAdministratorForTest = () => true,
                BluetoothRestartReconnectDelayMs = 0
            };
            vm.EnvironmentVm.RestartBluetoothAdapterOverride = () => Task.FromResult((true, "Restarted OK"));
            vm.EnvironmentVm.ReportWudfTapDeviceState(readyAddr, "Chromecast Remote", 3468, WudfTapStatus.Failed, "stale_gadget_loaded");

            await vm.EnvironmentVm.RestartWudfBluetoothCommand.ExecuteAsync(null);

            Assert.Equal(1, bluetooth.NotifySystemResumeCount);
            Assert.Equal([readyAddr], bluetooth.DisconnectedAddresses);
            Assert.Equal([readyAddr], bluetooth.VoiceSettingsAppliedAddresses);
            Assert.Equal([readyAddr], bluetooth.ConnectedAddresses);
            Assert.DoesNotContain(offlineAddr, bluetooth.DisconnectedAddresses);
            Assert.DoesNotContain(offlineAddr, bluetooth.ConnectedAddresses);
            int disconnectIdx = bluetooth.LifecycleCalls.IndexOf($"disconnect:0x{readyAddr:X12}");
            int voiceSettingsIdx = bluetooth.LifecycleCalls.IndexOf($"voiceSettings:0x{readyAddr:X12}");
            int connectIdx = bluetooth.LifecycleCalls.IndexOf($"connect:0x{readyAddr:X12}");
            Assert.True(disconnectIdx >= 0 && voiceSettingsIdx > disconnectIdx && connectIdx > voiceSettingsIdx);
        }
        finally
        {
            if (File.Exists(configPath)) File.Delete(configPath);
            if (File.Exists(configPath + ".bak")) File.Delete(configPath + ".bak");
        }
    }

    [Fact]
    public async Task MainViewModel_RecoverAfterBluetoothRestartAsync_WhenNoReadyRemotes_OnlyResumesAndRefreshes()
    {
        const ulong offlineAddr = 0x961B5CF862EB;
        string configPath = Path.Combine(Path.GetTempPath(), $"rb-bt-recover-empty-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(configPath);
            config.Current.Devices.Add(new RemoteDevice { Id = "offline", Name = "G10_REMOTE", BluetoothAddress = offlineAddr });

            var bluetooth = new TestBluetoothManager();
            using var vm = new MainViewModel(config, bluetooth)
            {
                IsAdministratorForTest = () => true,
                BluetoothRestartReconnectDelayMs = 0
            };

            await vm.RecoverAfterBluetoothRestartAsync();

            Assert.Equal(1, bluetooth.NotifySystemResumeCount);
            Assert.Empty(bluetooth.DisconnectedAddresses);
            Assert.Empty(bluetooth.ConnectedAddresses);
            Assert.Empty(bluetooth.VoiceSettingsAppliedAddresses);
        }
        finally
        {
            if (File.Exists(configPath)) File.Delete(configPath);
            if (File.Exists(configPath + ".bak")) File.Delete(configPath + ".bak");
        }
    }

    [Fact]
    public async Task MainViewModel_RecoverAfterBluetoothRestartAsync_HandlesFalseReturnAndExceptionFromConnect()
    {
        const ulong falseAddr = 0x4754514CA28D;
        const ulong throwAddr = 0x961B5CF862EB;
        string configPath = Path.Combine(Path.GetTempPath(), $"rb-bt-recover-fail-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(configPath);
            config.Current.Devices.Add(new RemoteDevice { Id = "a", Name = "Remote A", BluetoothAddress = falseAddr });
            config.Current.Devices.Add(new RemoteDevice { Id = "b", Name = "Remote B", BluetoothAddress = throwAddr });

            var bluetooth = new TestBluetoothManager
            {
                ConnectAsyncOverride = addr => addr == falseAddr
                    ? Task.FromResult(false)
                    : Task.FromException<bool>(new InvalidOperationException("connect boom"))
            };
            bluetooth.ReadyAddresses.Add(falseAddr);
            bluetooth.ReadyAddresses.Add(throwAddr);

            using var vm = new MainViewModel(config, bluetooth)
            {
                IsAdministratorForTest = () => true,
                BluetoothRestartReconnectDelayMs = 0
            };

            await vm.RecoverAfterBluetoothRestartAsync();

            Assert.Equal(1, bluetooth.NotifySystemResumeCount);
            Assert.Equal(2, bluetooth.DisconnectedAddresses.Count);
            Assert.Contains(falseAddr, bluetooth.DisconnectedAddresses);
            Assert.Contains(throwAddr, bluetooth.DisconnectedAddresses);
            Assert.Contains(falseAddr, bluetooth.ConnectedAddresses);
            Assert.Contains(throwAddr, bluetooth.ConnectedAddresses);
        }
        finally
        {
            if (File.Exists(configPath)) File.Delete(configPath);
            if (File.Exists(configPath + ".bak")) File.Delete(configPath + ".bak");
        }
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Remote Buddy\\RemoteBuddy.App.exe\" --minimized", @"C:\Program Files\Remote Buddy\RemoteBuddy.App.exe")]
    [InlineData("C:\\Tools\\RemoteBuddy.App.exe --minimized", @"C:\Tools\RemoteBuddy.App.exe")]
    [InlineData("C:\\Program Files\\Remote Buddy\\RemoteBuddy.App.exe --minimized", @"C:\Program Files\Remote Buddy\RemoteBuddy.App.exe")]
    [InlineData("   ", null)]
    public void StartupService_ExtractExecutablePath_ParsesQuotedAndUnquotedPaths(string regValue, string? expectedPath)
    {
        Assert.Equal(expectedPath, RemoteBuddy.Platform.Windows.Services.StartupService.ExtractExecutablePath(regValue));
    }

    [Fact]
    public void OnboardingShortcutModeDoesNotChangeTheRemoteVoiceButton()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-onb-temp-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.InputTool.Tool = TargetInputTool.WeChatInput;
                cfg.InputTool.TriggerMode = VoiceTriggerMode.HoldToTalk;
                cfg.InputTool.Shortcut = "Ctrl+F5";
                cfg.Devices.Add(new RemoteDevice { Id = "dev1", BluetoothAddress = 0x112233445566, Name = "Xiaomi Remote" });
                cfg.SelectedDeviceId = "dev1";
            });

            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = 0x112233445566
            };

            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };
            var dev = config.Current.Devices[0];
            using var onboarding = new OnboardingViewModel(config, bt, WizardMode.Integration)
            {
                SelectedDevice = dev
            };
            onboarding.ApplyPreset("WindowsDictation"); // ClickToToggle + Win+H
            onboarding.NextStep();
            Assert.Equal(WizardStep.TranscriptionVerify, onboarding.CurrentWizardStep);

            vm.ActiveOnboardingVm = onboarding;

            // Xiaomi's physical release still ends capture when the input tool uses click-to-toggle.
            vm.HandleDeviceButton(dev.BluetoothAddress, RemoteButton.Voice, true, MainViewModel.InputSource.RawInput);
            vm.HandleDeviceButton(dev.BluetoothAddress, RemoteButton.Voice, false, MainViewModel.InputSource.RawInput);
            Assert.Equal(1, bt.StartVoiceSessionCount);
            Assert.Equal(1, bt.StopVoiceSessionCount);

            // Saved config remains untouched before completion
            Assert.Equal(TargetInputTool.WeChatInput, config.Current.InputTool.Tool);
            Assert.Equal(VoiceTriggerMode.HoldToTalk, config.Current.InputTool.TriggerMode);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(TargetInputTool.WeChatInput, VoiceTriggerMode.HoldToTalk, "Ctrl+F5")]
    [InlineData(TargetInputTool.DoubaoInput, VoiceTriggerMode.HoldToTalk, "RAlt")]
    [InlineData(TargetInputTool.DoubaoInput, VoiceTriggerMode.ClickToToggle, "RAlt")]
    [InlineData(TargetInputTool.Chatterfly, VoiceTriggerMode.HoldToTalk, "Ctrl+Shift+V")]
    [InlineData(TargetInputTool.Chatterfly, VoiceTriggerMode.ClickToToggle, "Ctrl+Shift+V")]
    [InlineData(TargetInputTool.Typeless, VoiceTriggerMode.HoldToTalk, "Ctrl+Alt+V")]
    [InlineData(TargetInputTool.Typeless, VoiceTriggerMode.ClickToToggle, "Ctrl+Alt+V")]
    [InlineData(TargetInputTool.WisprFlow, VoiceTriggerMode.HoldToTalk, "Ctrl+Win")]
    [InlineData(TargetInputTool.WindowsDictation, VoiceTriggerMode.ClickToToggle, "Win+H")]
    [InlineData(TargetInputTool.Custom, VoiceTriggerMode.HoldToTalk, "Ctrl+Alt+F9")]
    public void VoiceSession_PinsHeldKeysAndUsesCurrentKeyboardForStopClicks(
        TargetInputTool tool,
        VoiceTriggerMode triggerMode,
        string shortcut)
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-usbip-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.InputTool.Tool = tool;
                cfg.InputTool.TriggerMode = triggerMode;
                cfg.InputTool.Shortcut = shortcut;
            });

            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = 0x112233445566
            };
            bt.ReadyAddresses.Add(bt.ConnectedDeviceAddress);

            var fakeUsb = new FakeUsbKeyboardSender();
            var nativeEvents = new List<(string Edge, string Shortcut)>();
            using var vm = new MainViewModel(config, bt, executeMapping: null, loadUsbKeyboard: () => null)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = fakeUsb,
                SendVoiceShortcutDownForTest = key => { nativeEvents.Add(("down", key)); return true; },
                SendVoiceShortcutUpForTest = key => { nativeEvents.Add(("up", key)); return true; },
                SendVoiceShortcutClickForTest = key => { nativeEvents.Add(("click", key)); return true; }
            };

            bt.RaiseVoiceSessionStarted(bt.ConnectedDeviceAddress);
            config.Current.InputTool.Tool = tool == TargetInputTool.DoubaoInput ? TargetInputTool.WeChatInput : TargetInputTool.DoubaoInput;
            var replacement = new FakeUsbKeyboardSender();
            vm.UsbKeyboardForTest = replacement;
            bt.RaiseVoiceSessionEnded(bt.ConnectedDeviceAddress);

            bool hold = triggerMode == VoiceTriggerMode.HoldToTalk;
            Assert.Equal(hold ? [shortcut] : [], fakeUsb.DownCalls);
            Assert.Equal(hold ? [shortcut] : [], fakeUsb.UpCalls);
            Assert.Equal(hold ? [] : [shortcut], fakeUsb.ClickCalls);
            Assert.Equal(hold ? [] : [shortcut], replacement.ClickCalls);
            Assert.Empty(replacement.UpCalls);
            Assert.Empty(nativeEvents);
            Assert.False(vm.HasWarningBanner);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(VoiceTriggerMode.ClickToToggle, true)]
    [InlineData(VoiceTriggerMode.ClickToToggle, false)]
    [InlineData(VoiceTriggerMode.HoldToTalk, true)]
    public async Task DisconnectDuringVoice_EndsOnceAfterRepair(VoiceTriggerMode mode, bool repaired)
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-reconnect-{Guid.NewGuid():N}.json"));
        config.Current.InputTool.Tool = TargetInputTool.DoubaoInput;
        config.Current.InputTool.TriggerMode = mode;
        config.Current.InputTool.Shortcut = "RAlt";
        var bluetooth = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 1 };
        var first = new FakeUsbKeyboardSender();
        var next = new FakeUsbKeyboardSender();
        int loads = 0;
        using var vm = new MainViewModel(config, bluetooth, executeMapping: null,
            loadUsbKeyboard: () => ++loads == 1 ? first : repaired ? next : null,
            isAdministrator: () => true, activateUsbKeyboard: _ => true);
        var driver = vm.EnvironmentVm.UsbKeyboardDriver!;
        await driver.PendingOperation;
        bluetooth.RaiseVoiceSessionStarted(1);
        await vm.PendingVoiceShortcutTaskForTest;
        ActionFeedbackPresentation? failure = null;
        vm.ActionFeedbackCenter.PresentationChanged += item =>
        {
            if (item?.Kind == ActionFeedbackKind.Failure) failure = item;
        };
        first.IsReady = false;
        await driver.CheckAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await vm.PendingVoiceEndTaskForTest.WaitAsync(TimeSpan.FromSeconds(5));
        bluetooth.RaiseVoiceSessionEnded(1);
        Assert.Equal(1, bluetooth.StopVoiceSessionCount);
        Assert.Equal(mode == VoiceTriggerMode.ClickToToggle ? ["RAlt"] : [], first.ClickCalls);
        Assert.Equal(mode == VoiceTriggerMode.ClickToToggle && repaired ? ["RAlt"] : [], next.ClickCalls);
        Assert.Empty(next.UpCalls);
        if (repaired) Assert.Null(failure);
        else Assert.Equal(AppLocalization.Get("Feedback_Voice_StopToggleFailed"), failure?.Message);
    }

    [Theory]
    [InlineData(TargetInputTool.DoubaoInput, false, true)]
    [InlineData(TargetInputTool.DoubaoInput, true, false)]
    [InlineData(TargetInputTool.WeChatInput, false, true)]
    [InlineData(TargetInputTool.WeChatInput, true, false)]
    [InlineData(TargetInputTool.Chatterfly, false, true)]
    [InlineData(TargetInputTool.Chatterfly, true, false)]
    public void Startup_ShowsPermissionNoticeAtStandardPrivilege(
        TargetInputTool tool, bool administrator, bool expectNotice)
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-voice-startup-{Guid.NewGuid():N}.json"));
        config.Current.InputTool.Tool = tool;
        var bluetooth = new TestBluetoothManager();
        var restarted = false;
        using var vm = new MainViewModel(config, bluetooth, executeMapping: null,
            loadUsbKeyboard: () => null, isAdministrator: () => administrator)
        {
            RestartAsAdministratorForTest = () => { restarted = true; return false; }
        };

        vm.ShowVoiceShortcutStartupNotice();

        Assert.Equal(expectNotice, vm.HasWarningBanner);
        Assert.Null(vm.UsbKeyboardForTest);
        Assert.Equal(0, bluetooth.StartVoiceSessionCount);
        Assert.False(restarted);
        if (expectNotice)
        {
            Assert.Contains("普通用户权限", vm.WarningBannerMessage);
            Assert.Equal(AppLocalization.Get("Warning_Action_RestartAdmin"), vm.WarningBannerActionText);
            vm.ExecuteWarningBannerActionCommand.Execute(null);
            Assert.True(restarted);
        }
    }

    [Theory]
    [InlineData(TargetInputTool.DoubaoInput, "RAlt")]
    [InlineData(TargetInputTool.Chatterfly, "Ctrl+Shift+V")]
    public async Task FailedVirtualKeyboardLoadStopsVoiceWithoutFallingBack(TargetInputTool tool, string shortcut)
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-keyboard-load-{Guid.NewGuid():N}.json"));
        config.Current.InputTool.Tool = tool;
        config.Current.InputTool.Shortcut = shortcut;
        var bluetooth = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 1 };
        var nativeEvents = new List<string>();
        int loadCalls = 0;
        using var vm = new MainViewModel(config, bluetooth, executeMapping: null,
            loadUsbKeyboard: () => { loadCalls++; return null; }, isAdministrator: () => true)
        {
            SendVoiceShortcutDownForTest = key => { nativeEvents.Add(key); return true; },
            SendVoiceShortcutUpForTest = key => { nativeEvents.Add(key); return true; }
        };
        var failure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.ActionFeedbackCenter.PresentationChanged += presentation =>
        {
            if (presentation?.Kind == ActionFeedbackKind.Failure) failure.TrySetResult();
        };

        var driver = Assert.IsType<UsbKeyboardDriverViewModel>(vm.EnvironmentVm.UsbKeyboardDriver);
        await driver.PendingOperation;
        Assert.Equal(1, loadCalls);

        bluetooth.RaiseVoiceSessionStarted(1);
        await failure.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(SpinWait.SpinUntil(() => bluetooth.StopVoiceSessionCount == 1, TimeSpan.FromSeconds(2)));
        bluetooth.RaiseVoiceSessionEnded(1);

        Assert.Equal(1, loadCalls);
        Assert.Empty(nativeEvents);
        Assert.Null(vm.UsbKeyboardForTest);
        Assert.Contains("未能自动激活", vm.WarningBannerMessage);
        Assert.Same(driver, vm.EnvironmentVm.UsbKeyboardDriver);
    }

    [Fact]
    public async Task VoiceSession_WhenSendInputFails_StopsOnlyThatSession()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-voice-failure-{Guid.NewGuid():N}.json"));
        var bluetooth = new TestBluetoothManager();
        var fakeUsb = new FakeUsbKeyboardSender { NextResult = false };
        using var vm = new MainViewModel(config, bluetooth, executeMapping: null,
            loadUsbKeyboard: () => fakeUsb, activateUsbKeyboard: _ => true, isAdministrator: () => true)
        {
            AppComposerFocusForTest = new FakeAppComposerFocus { FocusEnabled = false }
        };
        await vm.EnvironmentVm.UsbKeyboardDriver!.PendingOperation;

        bluetooth.RaiseVoiceSessionStarted(1);
        Assert.True(SpinWait.SpinUntil(() => bluetooth.StopVoiceSessionCount == 1, TimeSpan.FromSeconds(2)));
        Assert.False(bluetooth.IsStreaming);
        bluetooth.RaiseVoiceSessionEnded(1);
        Assert.Empty(fakeUsb.UpCalls);

        fakeUsb.NextResult = true;
        bluetooth.RaiseVoiceSessionStarted(2);
        Assert.True(SpinWait.SpinUntil(() => fakeUsb.DownCalls.Count == 2, TimeSpan.FromSeconds(2)));
        Assert.Equal(1, bluetooth.StopVoiceSessionCount);
        bluetooth.RaiseVoiceSessionEnded(2);
        Assert.True(SpinWait.SpinUntil(() => fakeUsb.UpCalls.Count == 1, TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public void SettingsSaveFailureBannerRetriesAndLeavesOtherWarningsVisible()
    {
        string directory = Directory.CreateTempSubdirectory("rb-save-feedback-").FullName;
        try
        {
            string path = Path.Combine(directory, "config.json");
            var config = new ConfigService(path);
            using var vm = new MainViewModel(config, new TestBluetoothManager());
            var observed = new List<bool>();
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(MainViewModel.HasSettingsSaveFailure))
                    observed.Add(vm.HasSettingsSaveFailure);
            };
            vm.WarningBannerMessage = "Existing runtime warning";

            Directory.CreateDirectory(path);
            vm.GeneralVm.VoiceAutoStopMinutes = 15;
            Assert.True(vm.HasSettingsSaveFailure);
            vm.RetrySettingsSaveCommand.Execute(null);
            Assert.True(vm.HasSettingsSaveFailure);

            Directory.Delete(path);
            vm.RetrySettingsSaveCommand.Execute(null);
            Assert.False(vm.HasSettingsSaveFailure);
            Assert.Equal([true, false], observed);
            Assert.Equal("Existing runtime warning", vm.WarningBannerMessage);
            Assert.Equal(15, new ConfigService(path).Current.VoiceAutoStopMinutes);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ConfigReadBlockedBanner_RecoversViaRetryAndReloadCommands()
    {
        string directory = Directory.CreateTempSubdirectory("rb-read-blocked-").FullName;
        try
        {
            string path = Path.Combine(directory, "config.json");
            var initial = new ConfigService(path);
            initial.Current.HasCompletedOnboarding = true;
            initial.Current.SelectedDeviceId = "KEEP_DEV";
            initial.Current.VoiceAutoStopMinutes = 15;
            initial.Current.Devices.Add(new RemoteDevice
            {
                Id = "KEEP_DEV",
                Name = "Saved Remote",
                BluetoothAddress = 0x112233445566,
                ModelType = RemoteModelType.GoogleG9N9N
            });
            Assert.True(initial.Save());

            ConfigService blockedConfig;
            MainViewModel vm;
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                blockedConfig = new ConfigService(path);
                vm = new MainViewModel(blockedConfig, new TestBluetoothManager());
                Assert.True(vm.HasConfigReadBlocked);
                Assert.False(vm.HasSettingsSaveFailure);

                vm.RetrySettingsSaveCommand.Execute(null);
                Assert.True(vm.HasConfigReadBlocked);
            }

            using (vm)
            {
                vm.RetrySettingsSaveCommand.Execute(null);
                Assert.False(vm.HasConfigReadBlocked);
                Assert.False(vm.HasSettingsSaveFailure);
                Assert.False(blockedConfig.IsReadBlocked);
                Assert.Contains(vm.DevicesVm.DiscoveredDevices, d => d.Id == "KEEP_DEV");
                Assert.Equal(15, vm.GeneralVm.VoiceAutoStopMinutes);
                Assert.True(blockedConfig.Save());
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void MappedCycleVoiceInputModeWaitsForReleaseUsesLatestTargetAndPersistsSelection()
    {
        const ulong address = 0x112233445566;
        string directory = Directory.CreateTempSubdirectory("rb-cycle-voice-modes-").FullName;
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
            string path = Path.Combine(directory, "config.json");
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.VoiceInputModes.Save(new VoiceInputMode
                {
                    Tool = TargetInputTool.WeChatInput,
                    TriggerMode = VoiceTriggerMode.HoldToTalk,
                    Shortcut = "Ctrl+F9",
                    Name = "微信听写"
                }, 0);
                cfg.SyncInputToolFromActiveVoiceMode();
                cfg.Devices.Add(new RemoteDevice
                {
                    Id = "g9",
                    BluetoothAddress = address,
                    ModelType = RemoteModelType.GoogleG9N9N,
                    Mappings =
                    [
                        new ButtonMapping
                        {
                            Button = RemoteButton.Home,
                            SingleClick = new ConfiguredButtonAction { Action = ButtonAction.CycleVoiceInputMode }
                        },
                        new ButtonMapping
                        {
                            Button = RemoteButton.Back,
                            SingleClick = new ConfiguredButtonAction { Action = ButtonAction.SelectVoiceMode, VoiceModeIndex = 4 }
                        }
                    ]
                });
            });
            var bluetooth = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = address };
            var fakeUsb = new FakeUsbKeyboardSender();
            using var vm = new MainViewModel(config, bluetooth)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = fakeUsb
            };

            // With fewer than 2 saved modes, cycling reports a failure HUD and never sends keys.
            PressCycleButton();
            Assert.Equal(ActionFeedbackKind.Failure, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            Assert.Equal(AppLocalization.Get("VoiceMode_NeedMore"), vm.ActionFeedbackCenter.CurrentPresentation?.Message);
            Assert.Empty(fakeUsb.DownCalls);

            // Add mode 2 (Doubao/RAlt) and mode 3 (WindowsDictation/Win+H).
            config.Update(cfg =>
            {
                cfg.VoiceInputModes.Save(new VoiceInputMode
                {
                    Tool = TargetInputTool.DoubaoInput,
                    TriggerMode = VoiceTriggerMode.HoldToTalk,
                    Shortcut = "RAlt",
                    Name = "豆包翻译"
                }, 1);
                cfg.VoiceInputModes.Save(new VoiceInputMode
                {
                    Tool = TargetInputTool.WindowsDictation,
                    TriggerMode = VoiceTriggerMode.ClickToToggle,
                    Shortcut = "Win+H"
                }, 2);
            });
            vm.IntegrationsVm.Reload();

            // Press during recording: queued until session ends, resolves against queued index.
            bluetooth.RaiseVoiceSessionStarted(address);
            PressCycleButton(); // queued 1
            PressCycleButton(); // queued 2
            Assert.Equal(0, config.Current.VoiceInputModes.ActiveIndex);
            bluetooth.RaiseVoiceSessionEnded(address);
            Assert.Equal(2, config.Current.VoiceInputModes.ActiveIndex);
            Assert.Equal(TargetInputTool.WindowsDictation, config.Current.InputTool.Tool);
            Assert.Equal(3, vm.BuildDiagnosticSnapshot().ActiveVoiceModeNumber);
            Assert.Equal(ActionFeedbackKind.Status, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            Assert.Contains("Windows 语音听写 · Win+H", vm.ActionFeedbackCenter.CurrentPresentation?.Title);

            // Cycling back to active while streaming cancels the pending switch.
            bluetooth.RaiseVoiceSessionStarted(address);
            PressCycleButton(); // queued 0
            PressCycleButton(); // queued 1
            PressCycleButton(); // back to 2 (active) -> cancels
            bluetooth.RaiseVoiceSessionEnded(address);
            Assert.Equal(2, config.Current.VoiceInputModes.ActiveIndex);

            // Active selection persists across reloads and survives onboarding open/cancel.
            Assert.Equal(2, new ConfigService(path).Current.VoiceInputModes.ActiveIndex);
            using (var integration = new OnboardingViewModel(config, bluetooth, WizardMode.Integration))
            {
                vm.ActiveOnboardingVm = integration;
                vm.ActiveOnboardingVm = null;
            }
            Assert.Equal(2, config.Current.VoiceInputModes.ActiveIndex);

            // Deletion is blocked while recording and succeeds once idle.
            bluetooth.RaiseVoiceSessionStarted(address);
            Assert.False(vm.DeleteVoiceInputMode(1));
            Assert.Equal(3, config.Current.VoiceInputModes.Entries.Count);
            bluetooth.RaiseVoiceSessionEnded(address);
            Assert.True(vm.DeleteVoiceInputMode(2));
            Assert.Equal(0, config.Current.VoiceInputModes.ActiveIndex);
            Assert.Equal(TargetInputTool.WeChatInput, config.Current.InputTool.Tool);
            Assert.Equal(2, new ConfigService(path).Current.VoiceInputModes.Entries.Count);

            config.Update(cfg =>
            {
                for (int i = 2; i < 5; i++)
                    cfg.VoiceInputModes.Save(new VoiceInputMode
                    {
                        Tool = TargetInputTool.DoubaoInput, Shortcut = $"Ctrl+F{i}", Name = $"听写 {i + 1}"
                    }, i);
            });
            bluetooth.RaiseVoiceSessionStarted(address);
            PressFifthButton();
            Assert.Equal(0, config.Current.VoiceInputModes.ActiveIndex);
            PressCycleButton(); // Wrap from the queued fifth mode to the active first mode.
            Assert.Equal("当前已是「微信听写」", vm.ActionFeedbackCenter.CurrentPresentation?.Title);
            bluetooth.RaiseVoiceSessionEnded(address);
            Assert.Equal(0, config.Current.VoiceInputModes.ActiveIndex);

            bluetooth.RaiseVoiceSessionStarted(address);
            PressFifthButton();
            Assert.Equal(0, config.Current.VoiceInputModes.ActiveIndex);
            bluetooth.RaiseVoiceSessionEnded(address);
            Assert.Equal(4, new ConfigService(path).Current.VoiceInputModes.ActiveIndex);
            Assert.Contains("听写 5", vm.ActionFeedbackCenter.CurrentPresentation?.Title);
            PressFifthButton();
            Assert.Equal(ActionFeedbackKind.Status, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            Assert.Equal("当前已是「听写 5」", vm.ActionFeedbackCenter.CurrentPresentation?.Title);
            Assert.Equal(4, config.Current.VoiceInputModes.ActiveIndex);
            PressCycleButton();
            Assert.Equal(0, config.Current.VoiceInputModes.ActiveIndex);
            Assert.True(vm.DeleteVoiceInputMode(4));
            PressFifthButton();
            Assert.Equal(AppLocalization.Get("VoiceMode_Missing"), vm.ActionFeedbackCenter.CurrentPresentation?.Message);
            Assert.Equal(0, config.Current.VoiceInputModes.ActiveIndex);

            void PressFifthButton()
            {
                vm.HandleDeviceButton(address, RemoteButton.Back, true);
                vm.HandleDeviceButton(address, RemoteButton.Back, false);
            }

            void PressCycleButton()
            {
                vm.HandleDeviceButton(address, RemoteButton.Home, true);
                vm.HandleDeviceButton(address, RemoteButton.Home, false);
            }
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void CycleVoiceInputMode_CancelsPendingSwitchWhenEnteringVoiceOnboardingAndUpdatesUsbIpRequirement()
    {
        const ulong address = 0x112233445566;
        string directory = Directory.CreateTempSubdirectory("rb-voice-mode-onboarding-").FullName;
        try
        {
            string path = Path.Combine(directory, "config.json");
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.VoiceInputModes.Save(new VoiceInputMode
                {
                    Tool = TargetInputTool.WeChatInput,
                    TriggerMode = VoiceTriggerMode.HoldToTalk,
                    Shortcut = "Ctrl+F9"
                }, 0);
                cfg.VoiceInputModes.Save(new VoiceInputMode
                {
                    Tool = TargetInputTool.DoubaoInput,
                    TriggerMode = VoiceTriggerMode.HoldToTalk,
                    Shortcut = "RAlt"
                }, 1);
                cfg.SyncInputToolFromActiveVoiceMode();
                cfg.Devices.Add(new RemoteDevice
                {
                    Id = "g9",
                    BluetoothAddress = address,
                    ModelType = RemoteModelType.GoogleG9N9N,
                    Mappings =
                    [
                        new ButtonMapping
                        {
                            Button = RemoteButton.Home,
                            SingleClick = new ConfiguredButtonAction { Action = ButtonAction.CycleVoiceInputMode }
                        }
                    ]
                });
            });
            var bluetooth = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = address };
            using var vm = new MainViewModel(config, bluetooth)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            Assert.True(vm.EnvironmentVm.UsbKeyboardDriver!.IsReady);
            Assert.True(vm.SwitchVoiceInputMode(1));
            Assert.Equal(1, config.Current.VoiceInputModes.ActiveIndex);
            Assert.True(vm.EnvironmentVm.UsbKeyboardDriver.IsReady);

            // Queue a switch back to mode 0 during streaming, then enter/dismiss voice onboarding.
            bluetooth.RaiseVoiceSessionStarted(address);
            Assert.True(vm.SwitchVoiceInputMode(0));
            using (var fullOnboarding = new OnboardingViewModel(config, bluetooth, WizardMode.Full))
            {
                vm.ActiveOnboardingVm = fullOnboarding;
                bluetooth.RaiseVoiceSessionEnded(address);
                vm.ActiveOnboardingVm = null;
            }
            Assert.Equal(1, config.Current.VoiceInputModes.ActiveIndex);
            Assert.True(vm.EnvironmentVm.UsbKeyboardDriver.IsReady);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void VoiceSession_WithoutAdministrator_ShowsUsbIpElevationBanner()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-usbip-noadmin-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.InputTool.Tool = TargetInputTool.DoubaoInput;
                cfg.InputTool.TriggerMode = VoiceTriggerMode.HoldToTalk;
                cfg.InputTool.Shortcut = "RAlt";
            });

            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = 0x112233445566
            };
            bt.ReadyAddresses.Add(bt.ConnectedDeviceAddress);

            var fakeUsb = new FakeUsbKeyboardSender();
            using var vm = new MainViewModel(config, bt, executeMapping: null, loadUsbKeyboard: () => null)
            {
                IsAdministratorForTest = () => false,
                UsbKeyboardForTest = fakeUsb
            };

            bt.RaiseVoiceSessionStarted(bt.ConnectedDeviceAddress);
            bt.RaiseVoiceSessionEnded(bt.ConnectedDeviceAddress);

            Assert.Empty(fakeUsb.DownCalls);
            Assert.Equal(0, fakeUsb.ReleaseCalls);
            Assert.True(vm.HasWarningBanner);
            Assert.Contains("管理员权限", vm.WarningBannerMessage);
            Assert.Equal("以管理员身份重启", vm.WarningBannerActionText);

            Assert.NotNull(vm.ActionFeedbackCenter.CurrentPresentation);
            Assert.Equal(ActionFeedbackKind.Failure, vm.ActionFeedbackCenter.CurrentPresentation.Kind);
            Assert.Contains("语音输入", vm.ActionFeedbackCenter.CurrentPresentation.Title);
            Assert.Contains("管理员权限", vm.ActionFeedbackCenter.CurrentPresentation.Message);
            Assert.Equal("以管理员身份重启", vm.ActionFeedbackCenter.CurrentPresentation.RecoveryActionText);

            bool restarted = false;
            vm.RestartAsAdministratorForTest = () =>
            {
                restarted = true;
                return false;
            };
            vm.ActionFeedbackCenter.TriggerRecoveryAction();
            Assert.True(restarted);
            Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void OnboardingVerification_WhenUsbIpShortcutFails_BlocksProgressionAndShowsError()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-onb-fail-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var dev = new RemoteDevice { Id = "dev1", BluetoothAddress = 0x112233445566, Name = "Xiaomi Remote" };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;

            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = dev.BluetoothAddress
            };
            bt.ReadyAddresses.Add(dev.BluetoothAddress);

            var fakeUsb = new FakeUsbKeyboardSender();
            using var vm = new MainViewModel(config, bt, executeMapping: null, loadUsbKeyboard: () => null)
            {
                IsAdministratorForTest = () => false,
                UsbKeyboardForTest = fakeUsb
            };
            using var onboarding = new OnboardingViewModel(config, bt, WizardMode.Integration)
            {
                SelectedDevice = dev
            };
            onboarding.ApplyPreset("DoubaoInput");
            onboarding.NextStep();
            Assert.Equal(WizardStep.TranscriptionVerify, onboarding.CurrentWizardStep);

            vm.ActiveOnboardingVm = onboarding;
            bt.RaiseVoiceSessionStarted(dev.BluetoothAddress);
            bt.RaiseVoiceSessionEnded(dev.BluetoothAddress);

            Assert.Contains("管理员权限", onboarding.ValidationError);

            onboarding.TranscriptionTestText = "手动输入";
            onboarding.IsTranscriptionVerified = true;
            onboarding.NextStep();

            Assert.Equal(WizardStep.TranscriptionVerify, onboarding.CurrentWizardStep);
            Assert.Contains("管理员权限", onboarding.ValidationError);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ActionFeedbackSettingsAndMappedExecution_ControlSuccessAndFailurePresentations()
    {
        string path = Path.Combine(Path.GetTempPath(), $"action-feedback-vm-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 0x112233445566 };
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => false,
                SendShortcutClickForTest = _ => true,
                SendMediaForTest = _ => true
            };

            // Default settings: HideAll=false, HideSuccess=true, GeneralVm/SettingsVm synchronized.
            Assert.False(vm.GeneralVm.HideAllActionFeedback);
            Assert.True(vm.GeneralVm.HideSuccessActionFeedback);
            Assert.True(vm.GeneralVm.IsSuccessActionFeedbackToggleEnabled);
            Assert.False(vm.SettingsVm.HideAllActionFeedback);
            Assert.True(vm.SettingsVm.HideSuccessActionFeedback);

            // Discrete success is hidden by default.
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Ok, new ConfiguredButtonAction { Action = ButtonAction.Screenshot });
            Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);

            // Turning off HideSuccess shows discrete success HUD while skipping continuous controls.
            vm.GeneralVm.HideSuccessActionFeedback = false;
            Assert.False(vm.SettingsVm.HideSuccessActionFeedback);
            Assert.False(config.Current.HideSuccessActionFeedback);

            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Ok, new ConfiguredButtonAction { Action = ButtonAction.Screenshot });
            Assert.Equal(ActionFeedbackKind.Success, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            Assert.Equal("已执行「截屏」", vm.ActionFeedbackCenter.CurrentPresentation?.Title);

            vm.ActionFeedbackCenter.Dismiss();
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Left, new ConfiguredButtonAction { Action = ButtonAction.ArrowLeft });
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.VolumeUp, new ConfiguredButtonAction { Action = ButtonAction.VolumeUp });
            Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);

            // Non-admin mapped shortcut failure shows elevation hint and recovery action.
            vm.SendShortcutClickForTest = _ => false;
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Menu, new ConfiguredButtonAction { Action = ButtonAction.CustomShortcut, Shortcut = "Ctrl+K" });
            Assert.Equal(ActionFeedbackKind.Failure, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            Assert.Equal("「Ctrl+K」未执行", vm.ActionFeedbackCenter.CurrentPresentation?.Title);
            Assert.Contains("管理员身份", vm.ActionFeedbackCenter.CurrentPresentation?.Message);
            Assert.Equal("以管理员身份重启", vm.ActionFeedbackCenter.CurrentPresentation?.RecoveryActionText);

            // Toggling HideAllActionFeedback immediately dismisses active HUD and disables success toggle.
            vm.SettingsVm.HideAllActionFeedback = true;
            Assert.True(vm.GeneralVm.HideAllActionFeedback);
            Assert.False(vm.GeneralVm.IsSuccessActionFeedbackToggleEnabled);
            Assert.False(vm.SettingsVm.IsSuccessActionFeedbackToggleEnabled);
            Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);

            // Even with HideAll=true, onboarding voice failure still sets ValidationError and WarningBannerMessage.
            var dev = new RemoteDevice { Id = "dev1", BluetoothAddress = bt.ConnectedDeviceAddress, Name = "G9N9N" };
            config.Current.Devices.Add(dev);
            using var onboarding = new OnboardingViewModel(config, bt, WizardMode.Integration) { SelectedDevice = dev };
            onboarding.ApplyPreset("DoubaoInput");
            onboarding.NextStep();
            vm.ActiveOnboardingVm = onboarding;
            vm.UsbKeyboardForTest = new FakeUsbKeyboardSender();
            bt.RaiseVoiceSessionStarted(dev.BluetoothAddress);
            bt.RaiseVoiceSessionEnded(dev.BluetoothAddress);
            Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);
            Assert.Contains("管理员权限", onboarding.ValidationError);
            Assert.Contains("管理员权限", vm.WarningBannerMessage);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ActionFeedbackMode_SyncsBetweenGeneralSettingsAndConfig()
    {
        string path = Path.Combine(Path.GetTempPath(), $"feedback-mode-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager();
            using var vm = new MainViewModel(config, bt);

            Assert.Equal(ActionFeedbackDisplayMode.HideSuccess, vm.GeneralVm.ActionFeedbackMode);
            Assert.Equal(ActionFeedbackDisplayMode.HideSuccess, vm.SettingsVm.ActionFeedbackMode);

            vm.GeneralVm.ActionFeedbackMode = ActionFeedbackDisplayMode.All;
            Assert.False(config.Current.HideAllActionFeedback);
            Assert.False(config.Current.HideSuccessActionFeedback);
            Assert.Equal(ActionFeedbackDisplayMode.All, vm.SettingsVm.ActionFeedbackMode);

            vm.SettingsVm.ActionFeedbackMode = ActionFeedbackDisplayMode.Off;
            Assert.True(config.Current.HideAllActionFeedback);
            Assert.False(vm.GeneralVm.IsSuccessActionFeedbackToggleEnabled);
            Assert.Equal(ActionFeedbackDisplayMode.Off, vm.GeneralVm.ActionFeedbackMode);

            vm.GeneralVm.ActionFeedbackMode = ActionFeedbackDisplayMode.HideSuccess;
            Assert.False(config.Current.HideAllActionFeedback);
            Assert.True(config.Current.HideSuccessActionFeedback);
            Assert.True(vm.SettingsVm.IsSuccessActionFeedbackToggleEnabled);
            Assert.Equal(ActionFeedbackDisplayMode.HideSuccess, vm.SettingsVm.ActionFeedbackMode);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task FocusInputAction_ReportsFeedbackOnlyAfterAsyncFocusCompletes()
    {
        string path = Path.Combine(Path.GetTempPath(), $"focus-feedback-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg => cfg.HideSuccessActionFeedback = false);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 0x112233445566 };
            var focus = new FakeExplicitFocus
            {
                Target = new AppFocusTarget(123, 456, "wechat"),
                Completion = new TaskCompletionSource<AppFocusResult>(TaskCreationOptions.RunContinuationsAsynchronously)
            };
            using var vm = new MainViewModel(config, bt) { AppComposerFocusForTest = focus };

            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Ok, new ConfiguredButtonAction { Action = ButtonAction.FocusInput });
            Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);

            var success = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var failure = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.ActionFeedbackCenter.PresentationChanged += presentation =>
            {
                if (presentation?.Kind == ActionFeedbackKind.Success) success.TrySetResult();
                if (presentation?.Kind == ActionFeedbackKind.Failure) failure.TrySetResult();
            };
            focus.Completion.SetResult(AppFocusResult.ComposerFocused);
            await success.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(ActionFeedbackKind.Success, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            Assert.Equal("已执行「聚焦输入框」", vm.ActionFeedbackCenter.CurrentPresentation?.Title);

            vm.ActionFeedbackCenter.Dismiss();
            focus.Completion = new TaskCompletionSource<AppFocusResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Ok, new ConfiguredButtonAction { Action = ButtonAction.FocusInput });
            focus.Completion.SetResult(AppFocusResult.ComposerUnavailable);
            await failure.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(ActionFeedbackKind.Failure, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            Assert.Equal("「聚焦输入框」未执行", vm.ActionFeedbackCenter.CurrentPresentation?.Title);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false, false, "需要管理员权限")]
    [InlineData(true, false, "未能自动激活")]
    [InlineData(true, true, "冲突")]
    public async Task VirtualKeyboardFailureReportsTheSpecificReason(bool administrator, bool keyboardReady, string expected)
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-keyboard-reason-{Guid.NewGuid():N}.json"));
        config.Current.InputTool.Tool = TargetInputTool.Chatterfly;
        config.Current.InputTool.Shortcut = "Ctrl+Shift+V";
        var bluetooth = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 1 };
        var keyboard = new FakeUsbKeyboardSender { NextResult = false };
        using var vm = new MainViewModel(config, bluetooth, executeMapping: null,
            loadUsbKeyboard: () => keyboardReady ? keyboard : null,
            isAdministrator: () => administrator);
        var driver = Assert.IsType<UsbKeyboardDriverViewModel>(vm.EnvironmentVm.UsbKeyboardDriver);
        if (keyboardReady) driver.SetKeyboardForTest(keyboard);

        var failure = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.ActionFeedbackCenter.PresentationChanged += presentation =>
        {
            if (presentation?.Kind == ActionFeedbackKind.Failure) failure.TrySetResult(presentation.Message);
        };

        bluetooth.RaiseVoiceSessionStarted(1);
        var message = await failure.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(!keyboardReady, vm.HasWarningBanner);
        Assert.Contains(expected, keyboardReady ? message : vm.WarningBannerMessage);
        bluetooth.RaiseVoiceSessionEnded(1);
    }

    [Fact]
    public void ResetVoiceState_ClickToToggle_ClearsLocalStateWithoutSendingStopClick()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-reset-tap-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.InputTool.Tool = TargetInputTool.WindowsDictation;
                cfg.InputTool.TriggerMode = VoiceTriggerMode.ClickToToggle;
                cfg.InputTool.Shortcut = "Win+H";
            });
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 0x112233445566 };
            bt.ReadyAddresses.Add(bt.ConnectedDeviceAddress);

            var fakeUsb = new FakeUsbKeyboardSender();
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = fakeUsb
            };

            bt.RaiseVoiceSessionStarted(bt.ConnectedDeviceAddress);
            Assert.True(vm.IsVoiceActive);
            Assert.True(vm.MappingVm.IsVoiceActive);
            Assert.Equal(["Win+H"], fakeUsb.ClickCalls);

            // Pure reset must NOT emit a second ClickToToggle tap.
            vm.ResetVoiceState();
            Assert.False(vm.IsVoiceActive);
            Assert.False(vm.MappingVm.IsVoiceActive);
            Assert.Equal(0f, vm.CurrentAudioLevel);
            Assert.Equal(1, bt.ResetVoiceStateCount);
            Assert.Equal(["Win+H"], fakeUsb.ClickCalls);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ResetVoiceState_HoldToTalk_ReleasesHeldShortcutAndClearsLocalState()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-reset-hold-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.InputTool.Tool = TargetInputTool.WeChatInput;
                cfg.InputTool.TriggerMode = VoiceTriggerMode.HoldToTalk;
                cfg.InputTool.Shortcut = "Ctrl+F5";
            });
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 0x112233445566 };
            bt.ReadyAddresses.Add(bt.ConnectedDeviceAddress);

            var fakeUsb = new FakeUsbKeyboardSender();
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = fakeUsb
            };

            bt.RaiseVoiceSessionStarted(bt.ConnectedDeviceAddress);
            Assert.True(vm.IsVoiceActive);
            Assert.Equal(["Ctrl+F5"], fakeUsb.DownCalls);
            Assert.Empty(fakeUsb.UpCalls);

            // Resetting during HoldToTalk must still release the held shortcut.
            vm.ResetVoiceState();
            Assert.False(vm.IsVoiceActive);
            Assert.False(vm.MappingVm.IsVoiceActive);
            Assert.Equal(1, bt.ResetVoiceStateCount);
            Assert.Equal(["Ctrl+F5"], fakeUsb.UpCalls);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void GattButtonEvent_RoutesVendorTvButtonsThroughMappingAndRecordsGattCaptureSource()
    {
        string path = Path.Combine(Path.GetTempPath(), $"vib-gatt-tv-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x4754514C6FCC;
            bt.ReadyAddresses.Add(addr);
            var executed = new List<ButtonAction>();
            var device = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.VolumeUp,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.VolumeUp }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.Power,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.LockScreen }
                    }
                ]
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Action));
            bt.RaiseGattButtonEvent(addr, RemoteButton.VolumeUp, true);
            bt.RaiseGattButtonEvent(addr, RemoteButton.VolumeUp, false);
            bt.RaiseGattButtonEvent(addr, RemoteButton.Power, true);
            bt.RaiseGattButtonEvent(addr, RemoteButton.Power, false);

            Assert.Equal([ButtonAction.VolumeUp, ButtonAction.LockScreen], executed);
            Assert.Equal(OrdinaryButtonCaptureStatus.Unverified, device.OrdinaryButtonCapture);
            Assert.True(device.OrdinaryButtonCaptureSources.HasFlag(OrdinaryButtonCaptureSource.Gatt));
            Assert.Contains("GATT", device.OrdinaryButtonCaptureSummary);

            // Once ordinary buttons are decoded via WudfTap/HID, the summary reflects the combined sources.
            device.OrdinaryButtonCapture = OrdinaryButtonCaptureStatus.Decoded;
            device.OrdinaryButtonCaptureSources |= OrdinaryButtonCaptureSource.WudfTap;
            Assert.Contains("Frida", device.OrdinaryButtonCaptureSummary);
            Assert.Contains("GATT", device.OrdinaryButtonCaptureSummary);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void WinRtBluetoothManager_HandleVendorTvControlPacketForTest_EmitsGattButtonEventForValidPayloads()
    {
        const ulong addr = 0x112233445566;
        using var manager = new RemoteBuddy.Platform.Windows.Bluetooth.WinRtBluetoothManager();
        var received = new List<(ulong Address, RemoteButton Button, bool IsDown)>();
        manager.GattButtonEvent += (a, b, down) => received.Add((a, b, down));

        Assert.True(manager.HandleVendorTvControlPacketForTest([0x00, 0x00, 0x1A], addr));
        Assert.True(manager.HandleVendorTvControlPacketForTest([0x01, 0x00, 0x1A], addr));
        Assert.True(manager.HandleVendorTvControlPacketForTest([0x00, 0x00, 0xB2], addr));
        Assert.False(manager.HandleVendorTvControlPacketForTest([0x00, 0x00, 0xFF], addr));
        Assert.False(manager.HandleVendorTvControlPacketForTest([0x00, 0x00], addr));

        (ulong Address, RemoteButton Button, bool IsDown)[] expected =
        [
            (addr, RemoteButton.Power, true),
            (addr, RemoteButton.Power, false),
            (addr, RemoteButton.Input, true)
        ];
        Assert.Equal(expected, received);
    }

    [Fact]
    public async Task LearnedChannel_RetriesTransientSaveFailureWithoutAnotherPress()
    {
        string path = Path.Combine(Path.GetTempPath(), $"channel-retry-{Guid.NewGuid():N}.json");
        try
        {
            const ulong address = 0x704F08221449;
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            bt.ReadyAddresses.Add(address);
            config.Current.Devices.Add(new RemoteDevice
            {
                Id = "g9", BluetoothAddress = address, ModelType = RemoteModelType.GoogleG9N9N
            });
            using var vm = new MainViewModel(config, bt, _ => { });
            var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            // Block the first atomic rename and release the path on the failure notification.
            Directory.CreateDirectory(path);
            config.SaveFailureChanged += () =>
            {
                if (config.HasSaveFailure) Directory.Delete(path);
                else recovered.TrySetResult();
            };
            vm.HandleDeviceButton(address, RemoteButton.Mute, true, MainViewModel.InputSource.RawInput);
            vm.HandleDeviceButton(address, RemoteButton.Mute, false, MainViewModel.InputSource.RawInput);
            await recovered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(config.HasSaveFailure);
            var restored = new ConfigService(path);
            Assert.Equal(OrdinaryButtonCaptureSource.RawInput,
                Assert.Single(restored.Current.Devices).PreferredButtonChannels[RemoteButton.Mute].Source);
        }
        finally
        {
            if (Directory.Exists(path)) Directory.Delete(path);
            File.Delete(path);
            File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void RawPreference_RestoresBeforeFirstHandle_AndSurvivesPartialRemoval()
    {
        string path = Path.Combine(Path.GetTempPath(), $"raw-pref-{Guid.NewGuid():N}.json");
        try
        {
            const ulong address = 0x704F08221449;
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            bt.ReadyAddresses.Add(address);
            var config = new ConfigService(path);
            var device = new RemoteDevice
            {
                Id = "g9", BluetoothAddress = address, ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = [new ButtonMapping { Button = RemoteButton.Mute,
                    SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Space } }]
            };
            device.PreferredButtonChannels[RemoteButton.Mute] = new(OrdinaryButtonCaptureSource.RawInput, device.ModelType, null, null);
            config.Current.Devices.Add(device);
            var actions = new List<ButtonAction>();
            long tick = 1000;
            using var vm = new MainViewModel(config, bt, a => actions.Add(a.Action))
            {
                RawInputRegistered = true, GetTickCount64ForTest = () => tick
            };
            void Tap(MainViewModel.InputSource source)
            {
                vm.HandleDeviceButton(address, RemoteButton.Mute, true, source);
                vm.HandleDeviceButton(address, RemoteButton.Mute, false, source);
                tick += 250;
            }
            Tap(MainViewModel.InputSource.Gatt);
            Assert.Empty(actions);
            Assert.Equal(OrdinaryButtonCaptureSource.RawInput, device.PreferredButtonChannels[RemoteButton.Mute].Source);
            Assert.True(vm.IsTargetDevice(1, "704F08221449&col01"));
            Assert.True(vm.IsTargetDevice(2, "704F08221449&col02"));
            Tap(MainViewModel.InputSource.RawInput);
            vm.HandleDeviceRemoval(1);
            Tap(MainViewModel.InputSource.Gatt);
            Assert.Single(actions);
            vm.HandleDeviceRemoval(2);
            Tap(MainViewModel.InputSource.Gatt);
            Assert.Equal([ButtonAction.Space, ButtonAction.Space], actions);
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".bak");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ButtonChannels_RestorePerRemoteAndButton_RelearnOnFirmwareChangeOrSilence(bool firmwareChanged)
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-channels-{Guid.NewGuid():N}.json");
        try
        {
            const ulong addr = 0x704F08221449;
            const ulong other = 0x1234;
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager
            {
                IsConnected = true, IsReady = true,
                ConnectedDeviceInformation = new(addr, FirmwareRevision: "26.5", ProductVersion: 0x0110)
            };
            foreach (ulong address in new[] { addr, other })
            {
                bt.ReadyAddresses.Add(address);
                config.Current.Devices.Add(new RemoteDevice
                {
                    Id = address.ToString("X"), BluetoothAddress = address,
                    ModelType = RemoteModelType.GoogleG9N9N,
                    Mappings = [new ButtonMapping { Button = RemoteButton.Mute,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Space } }]
                });
            }
            config.Current.SelectedDeviceId = config.Current.Devices[0].Id;
            long now = 1000;
            var actions = new List<ButtonAction>();
            using (var first = new MainViewModel(config, bt, a => actions.Add(a.Action)))
            {
                var saved = config.Current.Devices[0].PreferredButtonChannels;
                first.HandleDeviceButton(addr, RemoteButton.Mute, false, MainViewModel.InputSource.WudfTap);
                first.HandleDeviceButton(addr, RemoteButton.Mute, true, MainViewModel.InputSource.RawInput);
                Assert.Empty(saved);
                first.HandleDeviceButton(addr, RemoteButton.Mute, false, MainViewModel.InputSource.RawInput);
                Assert.Equal(OrdinaryButtonCaptureSource.RawInput, saved[RemoteButton.Mute].Source);
                Assert.Contains("Mute:RawInput", first.BuildDiagnosticSnapshot().RemoteModel);
            }

            var loaded = new ConfigService(path);
            var prefs = loaded.Current.Devices.Single(d => d.BluetoothAddress == addr).PreferredButtonChannels;
            Assert.Equal("26.5", prefs[RemoteButton.Mute].Firmware);
            Assert.Single(prefs);
            Assert.Empty(loaded.Current.Devices.Single(d => d.BluetoothAddress == other).PreferredButtonChannels);
            if (firmwareChanged) bt.ConnectedDeviceInformation = new(addr, FirmwareRevision: "27.0");
            actions.Clear();
            using var second = new MainViewModel(loaded, bt, a => actions.Add(a.Action))
            {
                RawInputRegistered = true,
                GetTickCount64ForTest = () => now
            };
            void Tap(ulong address)
            {
                second.HandleDeviceButton(address, RemoteButton.Mute, true, MainViewModel.InputSource.Gatt);
                second.HandleDeviceButton(address, RemoteButton.Mute, false, MainViewModel.InputSource.Gatt);
            }
            Tap(addr);
            Assert.Equal(firmwareChanged ? 1 : 0, actions.Count);
            Tap(other);
            Assert.Equal(firmwareChanged ? 2 : 1, actions.Count);
            now += 1500;
            Tap(addr);
            Assert.Equal(OrdinaryButtonCaptureSource.Gatt, prefs[RemoteButton.Mute].Source);
            Assert.Equal(firmwareChanged ? 3 : 2, actions.Count);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void HandleDeviceButton_EnforcesSingleActiveChannelPriorityOrder_WudfHidRawGatt()
    {
        string path = Path.Combine(Path.GetTempPath(), $"channel-priority-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x704F08221449;
            bt.ReadyAddresses.Add(addr);
            var executed = new List<ButtonAction>();
            var device = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Mute,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Space }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.VolumeUp,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.VolumeUp }
                    }
                ]
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            long tick = 1000;
            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Action))
            {
                GetTickCount64ForTest = () => tick
            };

            void Tap(RemoteButton btn, MainViewModel.InputSource src)
            {
                tick += 300;
                vm.HandleDeviceButton(addr, btn, true, src);
                tick += 60;
                vm.HandleDeviceButton(addr, btn, false, src);
            }

            // 1. Only GATT observed -> GATT works.
            Tap(RemoteButton.Mute, MainViewModel.InputSource.Gatt);
            Assert.Equal([ButtonAction.Space], executed);

            // 2. RawInput observed -> RawInput wins over GATT; GATT is suppressed.
            Tap(RemoteButton.Mute, MainViewModel.InputSource.RawInput);
            Tap(RemoteButton.Mute, MainViewModel.InputSource.Gatt);
            Assert.Equal(2, executed.Count);

            // 3. HidReader observed -> HidReader wins over RawInput and GATT.
            Tap(RemoteButton.Mute, MainViewModel.InputSource.HidReader);
            Tap(RemoteButton.Mute, MainViewModel.InputSource.RawInput);
            Tap(RemoteButton.Mute, MainViewModel.InputSource.Gatt);
            Assert.Equal(3, executed.Count);

            // 4. WudfTap observed -> WudfTap wins over HidReader, RawInput, and GATT.
            Tap(RemoteButton.Mute, MainViewModel.InputSource.WudfTap);
            Tap(RemoteButton.Mute, MainViewModel.InputSource.HidReader);
            Tap(RemoteButton.Mute, MainViewModel.InputSource.RawInput);
            Tap(RemoteButton.Mute, MainViewModel.InputSource.Gatt);
            Assert.Equal(4, executed.Count);

            // 5. Different button on same device has independent channel ownership.
            Tap(RemoteButton.VolumeUp, MainViewModel.InputSource.Gatt);
            Assert.Equal(5, executed.Count);
            Assert.Equal(ButtonAction.VolumeUp, executed[^1]);

            // 6. WudfTap exits -> HidReader becomes active; RawInput and GATT stay suppressed.
            vm.SimulateRealtimeHidSourceExitForTest(addr, MainViewModel.InputSource.WudfTap);
            Tap(RemoteButton.Mute, MainViewModel.InputSource.HidReader);
            Tap(RemoteButton.Mute, MainViewModel.InputSource.RawInput);
            Tap(RemoteButton.Mute, MainViewModel.InputSource.Gatt);
            Assert.Equal(6, executed.Count);

            // 7. HidReader exits -> RawInput becomes active; GATT stays suppressed.
            vm.SimulateRealtimeHidSourceExitForTest(addr, MainViewModel.InputSource.HidReader);
            Tap(RemoteButton.Mute, MainViewModel.InputSource.RawInput);
            Tap(RemoteButton.Mute, MainViewModel.InputSource.Gatt);
            Assert.Equal(7, executed.Count);

            // 8. RawInput exits -> GATT resumes.
            vm.SimulateRealtimeHidSourceExitForTest(addr, MainViewModel.InputSource.RawInput);
            Tap(RemoteButton.Mute, MainViewModel.InputSource.Gatt);
            Assert.Equal(8, executed.Count);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(RemoteModelType.GoogleG9N9N, true, false, false)]
    [InlineData(RemoteModelType.GoogleGY3LE, true, false, false)]
    [InlineData(RemoteModelType.GoogleZTKAIR57, true, false, false)]
    [InlineData(RemoteModelType.T1Remote, true, true, false)]
    [InlineData(RemoteModelType.XiaomiRC001, false, false, true)]
    [InlineData(RemoteModelType.XiaomiRC003, false, false, true)]
    public void NativePolicies_DeclareDeviceSpecificBehavior(RemoteModelType model, bool homeMute, bool search, bool f5)
    {
        var keys = RemoteCatalog.Get(model).NativeKeys;
        Assert.Equal(NativeKeyPolicy.For(NativeKeyBehavior.BrowserBack), keys[RemoteButton.Back]);
        Assert.Equal(NativeKeyPolicy.For(NativeKeyBehavior.VolumeUp), keys[RemoteButton.VolumeUp]);
        Assert.Equal(NativeKeyPolicy.For(NativeKeyBehavior.VolumeDown), keys[RemoteButton.VolumeDown]);
        Assert.Equal(homeMute, keys.ContainsKey(RemoteButton.Home));
        Assert.Equal(homeMute, keys.ContainsKey(RemoteButton.Mute));
        Assert.Equal(search || f5, keys.ContainsKey(RemoteButton.Voice));
        if (homeMute)
        {
            Assert.Equal(NativeKeyPolicy.For(NativeKeyBehavior.BrowserHome), keys[RemoteButton.Home]);
            Assert.Equal(NativeKeyPolicy.For(NativeKeyBehavior.Mute), keys[RemoteButton.Mute]);
        }
        if (search) Assert.Equal(NativeKeyPolicy.For(NativeKeyBehavior.BrowserSearch), keys[RemoteButton.Voice]);
        if (f5) Assert.Equal(NativeKeyPolicy.For(NativeKeyBehavior.Refresh), keys[RemoteButton.Voice]);
    }

    [Fact]
    public void HandleDeviceButton_MidPressChannelPromotion_AllowsOriginatingSourceReleaseWithoutStuckKey()
    {
        string path = Path.Combine(Path.GetTempPath(), $"mid-press-promo-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x704F08221449;
            bt.ReadyAddresses.Add(addr);
            var executed = new List<ButtonAction>();
            var device = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Left,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Space },
                        LongPress = new ConfiguredButtonAction { Action = ButtonAction.ReturnKey }
                    }
                ]
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Action));

            // GATT initiates press, then HidReader arrives mid-press (promoting active channel to HidReader).
            vm.HandleDeviceButton(addr, RemoteButton.Left, true, MainViewModel.InputSource.Gatt);
            vm.HandleDeviceButton(addr, RemoteButton.Left, true, MainViewModel.InputSource.HidReader);
            // Originating GATT release must still end the held press cleanly instead of leaving the key stuck.
            vm.HandleDeviceButton(addr, RemoteButton.Left, false, MainViewModel.InputSource.Gatt);
            Assert.Equal([ButtonAction.Space], executed);

            // Subsequent presses from GATT are suppressed because HidReader now owns the button.
            vm.HandleDeviceButton(addr, RemoteButton.Left, true, MainViewModel.InputSource.Gatt);
            vm.HandleDeviceButton(addr, RemoteButton.Left, false, MainViewModel.InputSource.Gatt);
            Assert.Equal([ButtonAction.Space], executed);

            // HidReader continues to work normally.
            vm.HandleDeviceButton(addr, RemoteButton.Left, true, MainViewModel.InputSource.HidReader);
            vm.HandleDeviceButton(addr, RemoteButton.Left, false, MainViewModel.InputSource.HidReader);
            Assert.Equal([ButtonAction.Space, ButtonAction.Space], executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void HandleDeviceButton_StrayKeyUpFromHigherPrioritySource_DoesNotHijackActiveChannel()
    {
        string path = Path.Combine(Path.GetTempPath(), $"stray-up-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            const ulong addr = 0x704F08221449;
            bt.ReadyAddresses.Add(addr);
            var executed = new List<ButtonAction>();
            var device = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Mute,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Space }
                    }
                ]
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            long tick = 1000;
            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Action))
            {
                GetTickCount64ForTest = () => tick
            };

            // Active channel works normally.
            vm.HandleDeviceButton(addr, RemoteButton.Mute, true, MainViewModel.InputSource.Gatt);
            tick += 60;
            vm.HandleDeviceButton(addr, RemoteButton.Mute, false, MainViewModel.InputSource.Gatt);
            Assert.Equal([ButtonAction.Space], executed);

            // Stray key-up from HidReader must not claim ownership of Mute.
            tick += 200;
            vm.HandleDeviceButton(addr, RemoteButton.Mute, false, MainViewModel.InputSource.HidReader);

            // Subsequent press from the active channel still succeeds.
            tick += 200;
            vm.HandleDeviceButton(addr, RemoteButton.Mute, true, MainViewModel.InputSource.Gatt);
            tick += 60;
            vm.HandleDeviceButton(addr, RemoteButton.Mute, false, MainViewModel.InputSource.Gatt);
            Assert.Equal([ButtonAction.Space, ButtonAction.Space], executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MainViewModel_Onboarding_SuppressesLowerPriorityChannelEchoes()
    {
        string path = Path.Combine(Path.GetTempPath(), $"onb-dedup-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            const ulong addr = 0x704F08221449;
            var g9 = new RemoteDevice
            {
                Id = "g9",
                Name = "Chromecast Remote",
                BluetoothAddress = addr,
                ModelType = RemoteModelType.GoogleG9N9N
            };
            config.Current.Devices.Add(g9);

            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = addr
            };
            bt.ReadyAddresses.Add(addr);

            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };
            using var onboarding = new OnboardingViewModel(config, bt, WizardMode.DeviceOnly)
            {
                SelectedDevice = g9,
                IsDeviceConnected = true,
                CurrentStep = 2
            };
            vm.ActiveOnboardingVm = onboarding;

            // Press Back then Home via HidReader.
            vm.HandleDeviceButton(addr, RemoteButton.Back, true, MainViewModel.InputSource.HidReader);
            vm.HandleDeviceButton(addr, RemoteButton.Back, false, MainViewModel.InputSource.HidReader);
            vm.HandleDeviceButton(addr, RemoteButton.Home, true, MainViewModel.InputSource.HidReader);
            vm.HandleDeviceButton(addr, RemoteButton.Home, false, MainViewModel.InputSource.HidReader);
            Assert.Equal("已按下: 主页键 (Home)", onboarding.LastPressedButtonName);

            // Delayed GATT echo for Back must be suppressed and must not overwrite Home in the wizard.
            vm.HandleDeviceButton(addr, RemoteButton.Back, true, MainViewModel.InputSource.Gatt);
            vm.HandleDeviceButton(addr, RemoteButton.Back, false, MainViewModel.InputSource.Gatt);
            Assert.Equal("已按下: 主页键 (Home)", onboarding.LastPressedButtonName);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private sealed class FakeExplicitFocus : IAppComposerFocus
    {
        public AppFocusTarget? Target { get; set; }
        public TaskCompletionSource<AppFocusResult> Completion { get; set; } = new();
        public AppFocusTarget? Capture(AppConfig config) => null;
        public AppFocusTarget? CaptureForegroundForExplicitFocus(AppConfig config) => Target;
        public bool IsForeground(AppFocusTarget target) => true;
        public Task<AppFocusResult> FocusAsync(AppFocusTarget target, Func<bool> isVoiceLive, CancellationToken cancellationToken) => Completion.Task;
    }

    [Fact]
    public void UsbIpCustomShortcut_UpdatesDriverRequirementAcrossBaseAppOverrideAndDeviceRemoval()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-usbip-req-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Current.InputTool.Tool = TargetInputTool.WeChatInput;
            var dev = new RemoteDevice
            {
                Id = "g9",
                Name = "Chromecast Remote",
                BluetoothAddress = 0x112233445566,
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;

            var bt = new TestBluetoothManager();
            using var vm = new MainViewModel(config, bt, executeMapping: null, loadUsbKeyboard: () => null, isAdministrator: () => true);
            var driver = Assert.IsType<UsbKeyboardDriverViewModel>(vm.EnvironmentVm.UsbKeyboardDriver);
            // Unified USB/IP virtual keyboard is always required regardless of mappings or devices.
            Assert.Same(driver, vm.EnvironmentVm.UsbKeyboardDriver);

            vm.MappingVm.BeginEdit(RemoteButton.YouTube, ButtonTrigger.SingleClick);
            vm.MappingVm.ApplyCustomShortcut("Ctrl+Alt+O", ButtonAction.CustomShortcut);
            Assert.Same(driver, vm.EnvironmentVm.UsbKeyboardDriver);

            vm.MappingVm.AddApplicationMapping(@"C:\Apps\doubao.exe");
            vm.MappingVm.BeginEdit(RemoteButton.Netflix, ButtonTrigger.SingleClick);
            vm.MappingVm.ApplyCustomShortcut("Ctrl+Shift+O", ButtonAction.CustomShortcut);
            Assert.Same(driver, vm.EnvironmentVm.UsbKeyboardDriver);

            vm.DevicesVm.RemoveDevice(dev);
            Assert.Same(driver, vm.EnvironmentVm.UsbKeyboardDriver);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private sealed class BlockingUsbKeyboardSender : IUsbKeyboardSender
    {
        private readonly object _sync = new();
        private readonly List<string> _events = [];
        public TaskCompletionSource ClickEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim AllowClickFinish { get; } = new(false);
        public string? BlockShortcut { get; set; }
        public bool NextClickResult { get; set; } = true;
        public Func<string, Exception?>? ThrowOnClick { get; set; }
        public bool IsReady { get; set; } = true;

        public UsbShortcutResult SendShortcut(string shortcut, bool hold) =>
            (hold ? SendDown(shortcut) : SendClick(shortcut)) ? UsbShortcutResult.Sent :
                IsReady ? UsbShortcutResult.Conflict : UsbShortcutResult.DeviceFailure;

        public bool SendDown(string shortcut)
        {
            lock (_sync) _events.Add($"down:{shortcut}");
            return true;
        }

        public bool SendUp(string shortcut)
        {
            lock (_sync) _events.Add($"up:{shortcut}");
            return true;
        }

        public bool Release()
        {
            lock (_sync) _events.Add("release");
            return true;
        }

        public bool SendKey(ushort virtualKey, bool isKeyUp)
        {
            lock (_sync) _events.Add($"key:{virtualKey}:{(isKeyUp ? "up" : "down")}");
            return true;
        }

        public bool SendClick(string shortcut)
        {
            if (ThrowOnClick?.Invoke(shortcut) is { } ex) throw ex;
            lock (_sync) _events.Add($"click-start:{shortcut}");
            if (BlockShortcut == null || string.Equals(BlockShortcut, shortcut, StringComparison.Ordinal))
            {
                ClickEntered.TrySetResult();
                AllowClickFinish.Wait(TimeSpan.FromSeconds(10));
            }
            lock (_sync) _events.Add($"click-end:{shortcut}");
            return NextClickResult;
        }

        public string[] SnapshotEvents()
        {
            lock (_sync) return [.. _events];
        }

        public void Dispose()
        {
            AllowClickFinish.Set();
            AllowClickFinish.Dispose();
        }
    }

    [Fact]
    public async Task UsbIpCustomShortcut_UsesStartupKeyboardAndDispatchesViaUsbIpKeyboardWithoutSendInput()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-usbip-dispatch-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.InputTool.Tool = TargetInputTool.WeChatInput;
                cfg.HideSuccessActionFeedback = false;
                cfg.Devices.Add(new RemoteDevice
                {
                    Id = "g9",
                    Name = "Chromecast Remote",
                    BluetoothAddress = 0x112233445566,
                    ModelType = RemoteModelType.GoogleG9N9N,
                    Mappings =
                    [
                        new ButtonMapping
                        {
                            Button = RemoteButton.YouTube,
                            SingleClick = new ConfiguredButtonAction
                            {
                                Action = ButtonAction.CustomShortcut,
                                Shortcut = "Ctrl+Alt+O"
                            }
                        }
                    ]
                });
            });
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 0x112233445566 };
            bt.ReadyAddresses.Add(bt.ConnectedDeviceAddress);

            var fakeUsb = new FakeUsbKeyboardSender();
            int loadCalls = 0;
            int activateCalls = 0;
            var sendInputCalls = new List<string>();
            using var vm = new MainViewModel(config, bt, executeMapping: null,
                loadUsbKeyboard: () => { loadCalls++; return fakeUsb; },
                isAdministrator: () => true,
                activateUsbKeyboard: _ => { activateCalls++; return true; })
            {
                SendShortcutClickForTest = shortcut => { sendInputCalls.Add(shortcut); return true; }
            };

            var driver = Assert.IsType<UsbKeyboardDriverViewModel>(vm.EnvironmentVm.UsbKeyboardDriver);
            Assert.Same(driver, vm.EnvironmentVm.UsbKeyboardDriver);
            await driver.PendingOperation;
            Assert.Equal(1, loadCalls);
            Assert.Equal(1, activateCalls);
            Assert.Same(fakeUsb, driver.ReadyKeyboard);

            var usbShortcut = config.Current.Devices[0].Mappings[0].GetConfiguredAction(ButtonTrigger.SingleClick);
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.YouTube, usbShortcut);

            await vm.PendingUsbIpShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, loadCalls);
            Assert.Equal(1, activateCalls);
            Assert.Same(fakeUsb, driver.ReadyKeyboard);
            Assert.Equal(["Ctrl+Alt+O"], fakeUsb.ClickCalls);
            Assert.Empty(sendInputCalls);
            Assert.False(vm.HasWarningBanner);
            Assert.Equal(ActionFeedbackKind.Success, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);

            // Subsequent presses (including preset shortcuts) reuse the already-activated keyboard without re-activating.
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.YouTube, usbShortcut);
            await vm.PendingUsbIpShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(5));
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Netflix, new ConfiguredButtonAction { Action = ButtonAction.Copy });
            await vm.PendingUsbIpShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(1, activateCalls);
            Assert.Equal(["Ctrl+Alt+O", "Ctrl+Alt+O", "Ctrl+C"], fakeUsb.ClickCalls);
            Assert.Empty(sendInputCalls);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void UsbIpCustomShortcut_WithoutAdministrator_ShowsAdminWarningAndDoesNotSend()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-usbip-noadmin-custom-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Current.InputTool.Tool = TargetInputTool.WeChatInput;
            var dev = new RemoteDevice
            {
                Id = "g9",
                Name = "Chromecast Remote",
                BluetoothAddress = 0x112233445566,
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.YouTube,
                        SingleClick = new ConfiguredButtonAction
                        {
                            Action = ButtonAction.CustomShortcut,
                            Shortcut = "Ctrl+Alt+O"
                        }
                    }
                ]
            };
            config.Current.Devices.Add(dev);

            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = dev.BluetoothAddress };
            bt.ReadyAddresses.Add(dev.BluetoothAddress);

            var fakeUsb = new FakeUsbKeyboardSender();
            var sendInputCalls = new List<string>();
            using var vm = new MainViewModel(config, bt, executeMapping: null,
                loadUsbKeyboard: () => fakeUsb,
                isAdministrator: () => false)
            {
                UsbKeyboardForTest = fakeUsb,
                SendShortcutClickForTest = shortcut => { sendInputCalls.Add(shortcut); return true; }
            };

            // Startup notice warns about administrator privilege for the unified virtual keyboard.
            vm.ShowVoiceShortcutStartupNotice();
            Assert.True(vm.HasWarningBanner);
            Assert.Equal(AppLocalization.Get("Warning_UsbKeyboardAdmin"), vm.WarningBannerMessage);
            Assert.Contains("普通用户权限", vm.WarningBannerMessage);
            Assert.Equal("以管理员身份重启", vm.WarningBannerActionText);

            // Non-voice shortcuts gracefully fall back to SendInput when running without administrator privilege.
            vm.DismissWarningBanner();
            vm.ExecuteButtonAction(dev.BluetoothAddress, RemoteButton.YouTube, dev.Mappings[0].GetConfiguredAction(ButtonTrigger.SingleClick));

            Assert.Empty(fakeUsb.ClickCalls);
            Assert.Equal(["Ctrl+Alt+O"], sendInputCalls);
            Assert.False(vm.HasWarningBanner);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task UsbIpCustomShortcut_KeyLimitShowsTransientFeedbackWithoutChangingHeldKeys()
    {
        var config = new ConfigService(Path.Combine(Path.GetTempPath(), $"rb-key-limit-{Guid.NewGuid():N}.json"));
        var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 1 };
        int reports = 0;
        using var keyboard = new UsbIpKeyboard((_, _) => reports++);
        using var vm = new MainViewModel(config, bt, executeMapping: null,
            loadUsbKeyboard: () => keyboard, isAdministrator: () => true);
        await vm.EnvironmentVm.UsbKeyboardDriver!.PendingOperation;
        for (ushort vk = 'A'; vk <= 'F'; vk++) Assert.True(keyboard.SendKey(vk, false));

        vm.ExecuteButtonAction(1, RemoteButton.YouTube, new ConfiguredButtonAction
        {
            Action = ButtonAction.CustomShortcut,
            Shortcut = "Ctrl+G"
        });
        await vm.PendingUsbIpShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(6, reports);
        Assert.False(vm.HasWarningBanner);
        Assert.Equal(AppLocalization.Get("Feedback_Shortcut_KeyLimit"),
            vm.ActionFeedbackCenter.CurrentPresentation?.Message);
    }

    [Theory]
    [InlineData("Ctrl+Alt+O", false)]
    [InlineData("Ctrl+RAlt+O", true)]
    public async Task UsbIpCustomShortcut_PreservesExactHeldVoiceModifier(string shortcut, bool compatible)
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-usbip-voice-busy-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.InputTool.Tool = TargetInputTool.DoubaoInput;
                cfg.InputTool.TriggerMode = VoiceTriggerMode.HoldToTalk;
                cfg.InputTool.Shortcut = "RAlt";
            });

            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 0x112233445566 };
            bt.ReadyAddresses.Add(bt.ConnectedDeviceAddress);

            var reports = new List<(byte Modifiers, byte[] Keys)>();
            using var keyboard = new UsbIpKeyboard((mods, keys) => reports.Add((mods, keys.ToArray())));
            using var vm = new MainViewModel(config, bt, executeMapping: null,
                loadUsbKeyboard: () => keyboard, isAdministrator: () => true);
            await vm.EnvironmentVm.UsbKeyboardDriver!.PendingOperation;

            var usbShortcut = new ConfiguredButtonAction
            {
                Action = ButtonAction.CustomShortcut,
                Shortcut = shortcut
            };

            bt.RaiseVoiceSessionStarted(bt.ConnectedDeviceAddress);
            await vm.PendingVoiceShortcutTaskForTest;
            Assert.Equal((byte)0x40, Assert.Single(reports).Modifiers);
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.YouTube, usbShortcut);
            await vm.PendingUsbIpShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(vm.HasWarningBanner);
            if (compatible)
            {
                Assert.Equal(3, reports.Count);
                Assert.Equal((byte)0x41, reports[1].Modifiers);
                Assert.Equal(new byte[] { 0x12 }, reports[1].Keys);
            }
            else
            {
                Assert.Single(reports);
                Assert.Equal(AppLocalization.Get("Feedback_Shortcut_Conflict"),
                    vm.ActionFeedbackCenter.CurrentPresentation?.Message);
            }
            Assert.Equal((byte)0x40, reports[^1].Modifiers);
            Assert.Empty(reports[^1].Keys);
            bt.RaiseVoiceSessionEnded(bt.ConnectedDeviceAddress);
            await vm.PendingVoiceEndTaskForTest;
            Assert.Equal((byte)0, reports[^1].Modifiers);
            Assert.Empty(reports[^1].Keys);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task UsbIpCustomShortcut_SerializesWithUsbIpHoldToTalkVoiceStart()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-usbip-voice-serial-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.InputTool.Tool = TargetInputTool.DoubaoInput;
                cfg.InputTool.TriggerMode = VoiceTriggerMode.HoldToTalk;
                cfg.InputTool.Shortcut = "RAlt";
            });

            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 0x112233445566 };
            bt.ReadyAddresses.Add(bt.ConnectedDeviceAddress);

            using var blockingUsb = new BlockingUsbKeyboardSender();
            using var vm = new MainViewModel(config, bt, executeMapping: null,
                loadUsbKeyboard: () => blockingUsb,
                isAdministrator: () => true,
                activateUsbKeyboard: _ => true);
            var driver = Assert.IsType<UsbKeyboardDriverViewModel>(vm.EnvironmentVm.UsbKeyboardDriver);
            await driver.PendingOperation;

            var usbShortcut = new ConfiguredButtonAction
            {
                Action = ButtonAction.CustomShortcut,
                Shortcut = "Ctrl+Alt+O"
            };

            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.YouTube, usbShortcut);
            await blockingUsb.ClickEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Starting USB/IP HoldToTalk voice while SendClick is in flight must wait for SendClick to finish.
            bt.RaiseVoiceSessionStarted(bt.ConnectedDeviceAddress);
            Assert.Equal(["click-start:Ctrl+Alt+O"], blockingUsb.SnapshotEvents());

            blockingUsb.AllowClickFinish.Set();
            await vm.PendingUsbIpShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(5));
            await vm.PendingVoiceShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(["click-start:Ctrl+Alt+O", "click-end:Ctrl+Alt+O", "down:RAlt"], blockingUsb.SnapshotEvents());

            // Once voice holds RAlt, another USB/IP custom shortcut still dispatches cleanly without releasing RAlt.
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.YouTube, usbShortcut);
            await vm.PendingUsbIpShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(5));

            bt.RaiseVoiceSessionEnded(bt.ConnectedDeviceAddress);
            Assert.Equal(
                ["click-start:Ctrl+Alt+O", "click-end:Ctrl+Alt+O", "down:RAlt", "click-start:Ctrl+Alt+O", "click-end:Ctrl+Alt+O", "up:RAlt"],
                blockingUsb.SnapshotEvents());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task UsbIpCustomShortcut_SerializesWithUsbIpClickToToggleVoiceEnd()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-usbip-toggle-end-serial-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.VoiceInputModes.Save(new VoiceInputMode
                {
                    Tool = TargetInputTool.DoubaoInput,
                    TriggerMode = VoiceTriggerMode.ClickToToggle,
                    Shortcut = "RAlt"
                }, 0);
                cfg.VoiceInputModes.Save(new VoiceInputMode
                {
                    Tool = TargetInputTool.WindowsDictation,
                    TriggerMode = VoiceTriggerMode.ClickToToggle,
                    Shortcut = "Win+H"
                }, 1);
                cfg.SyncInputToolFromActiveVoiceMode();
            });

            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 0x112233445566 };
            bt.ReadyAddresses.Add(bt.ConnectedDeviceAddress);

            using var blockingUsb = new BlockingUsbKeyboardSender { BlockShortcut = "Ctrl+Alt+O" };
            using var vm = new MainViewModel(config, bt, executeMapping: null,
                loadUsbKeyboard: () => blockingUsb,
                isAdministrator: () => true,
                activateUsbKeyboard: _ => true);
            var driver = Assert.IsType<UsbKeyboardDriverViewModel>(vm.EnvironmentVm.UsbKeyboardDriver);
            await driver.PendingOperation;

            var usbShortcut = new ConfiguredButtonAction
            {
                Action = ButtonAction.CustomShortcut,
                Shortcut = "Ctrl+Alt+O"
            };

            bt.RaiseVoiceSessionStarted(bt.ConnectedDeviceAddress);
            await vm.PendingVoiceShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(["click-start:RAlt", "click-end:RAlt"], blockingUsb.SnapshotEvents());

            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.YouTube, usbShortcut);
            await blockingUsb.ClickEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Ending ClickToToggle voice while custom shortcut SendClick is in flight must defer without overlapping SendClick calls.
            Assert.True(vm.SwitchVoiceInputMode(1));
            bt.RaiseVoiceSessionEnded(bt.ConnectedDeviceAddress);
            Assert.True(vm.IsVoiceConfigurationBusy);
            Assert.False(vm.DeleteVoiceInputMode(0));
            Assert.Equal(0, config.Current.VoiceInputModes.ActiveIndex);
            Assert.Same(driver, vm.EnvironmentVm.UsbKeyboardDriver);
            Assert.Equal(["click-start:RAlt", "click-end:RAlt", "click-start:Ctrl+Alt+O"], blockingUsb.SnapshotEvents());

            blockingUsb.AllowClickFinish.Set();
            await vm.PendingUsbIpShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(5));
            await vm.PendingVoiceEndTaskForTest.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(vm.IsVoiceConfigurationBusy);
            Assert.Equal(1, config.Current.VoiceInputModes.ActiveIndex);
            Assert.Same(driver, vm.EnvironmentVm.UsbKeyboardDriver);

            Assert.Equal(
                ["click-start:RAlt", "click-end:RAlt", "click-start:Ctrl+Alt+O", "click-end:Ctrl+Alt+O", "click-start:RAlt", "click-end:RAlt"],
                blockingUsb.SnapshotEvents());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UsbIpCustomShortcut_FailedReport_OnlyWarnsForBrokenKeyboard(bool readyAfterFailure)
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-usbip-stale-banner-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Current.InputTool.Tool = TargetInputTool.WeChatInput;
            var dev = new RemoteDevice
            {
                Id = "g9",
                Name = "Chromecast Remote",
                BluetoothAddress = 0x112233445566,
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.YouTube,
                        SingleClick = new ConfiguredButtonAction
                        {
                            Action = ButtonAction.CustomShortcut,
                            Shortcut = "Ctrl+Alt+O"
                        }
                    }
                ]
            };
            config.Current.Devices.Add(dev);

            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = dev.BluetoothAddress };
            bt.ReadyAddresses.Add(dev.BluetoothAddress);

            var fallbackCalls = new List<string>();
            using var blockingUsb = new BlockingUsbKeyboardSender { NextClickResult = false };
            using var vm = new MainViewModel(config, bt, executeMapping: null,
                loadUsbKeyboard: () => blockingUsb,
                isAdministrator: () => true,
                activateUsbKeyboard: _ => true)
            {
                SendShortcutClickForTest = shortcut => { fallbackCalls.Add(shortcut); return true; }
            };
            var driver = Assert.IsType<UsbKeyboardDriverViewModel>(vm.EnvironmentVm.UsbKeyboardDriver);
            await driver.PendingOperation;

            vm.ExecuteButtonAction(dev.BluetoothAddress, RemoteButton.YouTube,
                dev.Mappings[0].GetConfiguredAction(ButtonTrigger.SingleClick));
            await blockingUsb.ClickEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            ActionFeedbackPresentation? feedback = null;
            vm.ActionFeedbackCenter.PresentationChanged += item => feedback = item;
            blockingUsb.IsReady = readyAfterFailure;
            blockingUsb.AllowClickFinish.Set();
            await vm.PendingUsbIpShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(5));
            await driver.PendingOperation;

            // The down report may already have succeeded. Never replay the shortcut.
            Assert.Empty(fallbackCalls);
            Assert.Equal(!readyAfterFailure, vm.HasWarningBanner);
            if (readyAfterFailure)
            {
                Assert.Equal(AppLocalization.Get("Feedback_Shortcut_Conflict"), feedback?.Message);
                Assert.Null(feedback?.RecoveryAction);
            }
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task UsbIpVoiceEnd_AsyncException_IsCaughtWithoutFaultingAndReportsFailure()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-usbip-end-ex-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.InputTool.Tool = TargetInputTool.DoubaoInput;
                cfg.InputTool.TriggerMode = VoiceTriggerMode.ClickToToggle;
                cfg.InputTool.Shortcut = "RAlt";
            });

            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = 0x112233445566 };
            bt.ReadyAddresses.Add(bt.ConnectedDeviceAddress);

            using var blockingUsb = new BlockingUsbKeyboardSender { BlockShortcut = "Ctrl+Alt+O" };
            using var vm = new MainViewModel(config, bt, executeMapping: null,
                loadUsbKeyboard: () => blockingUsb,
                isAdministrator: () => true,
                activateUsbKeyboard: _ => true);
            var driver = Assert.IsType<UsbKeyboardDriverViewModel>(vm.EnvironmentVm.UsbKeyboardDriver);
            await driver.PendingOperation;

            var usbShortcut = new ConfiguredButtonAction
            {
                Action = ButtonAction.CustomShortcut,
                Shortcut = "Ctrl+Alt+O"
            };

            bt.RaiseVoiceSessionStarted(bt.ConnectedDeviceAddress);
            await vm.PendingVoiceShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(5));

            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.YouTube, usbShortcut);
            await blockingUsb.ClickEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            blockingUsb.ThrowOnClick = key => key == "RAlt" ? new InvalidOperationException("driver IO error") : null;
            bt.RaiseVoiceSessionEnded(bt.ConnectedDeviceAddress);

            blockingUsb.AllowClickFinish.Set();
            await vm.PendingUsbIpShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(5));
            await vm.PendingVoiceEndTaskForTest.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(ActionFeedbackKind.Failure, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            Assert.Contains("USB/IP", vm.ActionFeedbackCenter.CurrentPresentation?.Message);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MappingChangeToDirectPassthrough_DuringHoldRepeat_StopsFurtherRepeats()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-gesture-cancel-repeat-{Guid.NewGuid():N}.json");
        try
        {
            const ulong addr = 0x4754514C6FCC;
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Right,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ArrowRight },
                        LongPress = new ConfiguredButtonAction { Action = ButtonAction.RepeatSingleClick }
                    }
                ]
            };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;

            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            bt.ReadyAddresses.Add(addr);
            var clock = new ControlledClock();
            var executed = new List<ButtonAction>();
            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Action))
            {
                ScheduleButtonGestureForTest = clock.Schedule
            };

            vm.HandleDeviceButton(addr, RemoteButton.Right, true);
            Assert.Equal([ButtonAction.ArrowRight], executed);
            clock.AdvanceTo(350);
            Assert.Equal(2, executed.Count);

            // Switch Right to DirectPassthrough while still held -> active repeat timer must cancel.
            vm.MappingVm.BeginEdit(RemoteButton.Right, ButtonTrigger.SingleClick);
            vm.MappingVm.SelectAction(ButtonAction.DirectPassthrough);

            clock.AdvanceTo(1000);
            Assert.Equal(2, executed.Count);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MappingChangeToDirectPassthrough_DuringDoubleClickWindow_CancelsPendingSingleClick()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-gesture-cancel-dbl-{Guid.NewGuid():N}.json");
        try
        {
            const ulong addr = 0x4754514C6FCC;
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Home,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TaskView },
                        DoubleClick = new ConfiguredButtonAction { Action = ButtonAction.Copy }
                    }
                ]
            };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;

            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            bt.ReadyAddresses.Add(addr);
            var clock = new ControlledClock();
            var executed = new List<ButtonAction>();
            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Action))
            {
                ScheduleButtonGestureForTest = clock.Schedule
            };

            vm.HandleDeviceButton(addr, RemoteButton.Home, true);
            vm.HandleDeviceButton(addr, RemoteButton.Home, false);
            Assert.Empty(executed);

            // Switch Home to DirectPassthrough before the 300ms double-click window expires.
            vm.MappingVm.BeginEdit(RemoteButton.Home, ButtonTrigger.SingleClick);
            vm.MappingVm.SelectAction(ButtonAction.DirectPassthrough);

            clock.AdvanceTo(400);
            Assert.Empty(executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void MappingChange_DuringPendingLongPress_CancelsOldLongPressAction()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-gesture-cancel-lp-{Guid.NewGuid():N}.json");
        try
        {
            const ulong addr = 0x4754514C6FCC;
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Ok,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ReturnKey },
                        LongPress = new ConfiguredButtonAction { Action = ButtonAction.CommandReturn }
                    }
                ]
            };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;

            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            bt.ReadyAddresses.Add(addr);
            var clock = new ControlledClock();
            var executed = new List<ButtonAction>();
            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Action))
            {
                ScheduleButtonGestureForTest = clock.Schedule
            };

            vm.HandleDeviceButton(addr, RemoteButton.Ok, true);
            clock.AdvanceTo(200);
            Assert.Empty(executed);

            // Rebind Ok LongPress while held -> old pending long-press timer must cancel.
            vm.MappingVm.BeginEdit(RemoteButton.Ok, ButtonTrigger.LongPress);
            vm.MappingVm.SelectAction(ButtonAction.PlayPause);

            clock.AdvanceTo(700);
            Assert.Empty(executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void ForegroundAppSwitch_BetweenGenericAndAppOverride_StopsActiveGesture()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-gesture-cancel-fg-{Guid.NewGuid():N}.json");
        try
        {
            const ulong addr = 0x4754514C6FCC;
            const string chromeExe = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
            const string notepadExe = @"C:\Windows\System32\notepad.exe";

            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Right,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.ArrowRight },
                        LongPress = new ConfiguredButtonAction { Action = ButtonAction.RepeatSingleClick }
                    }
                ],
                ApplicationButtonProfiles =
                [
                    new ApplicationButtonProfile
                    {
                        ExecutablePath = chromeExe,
                        Overrides =
                        [
                            new ButtonMapping
                            {
                                Button = RemoteButton.Right,
                                SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough }
                            }
                        ]
                    }
                ]
            };
            config.Current.Devices.Add(dev);
            config.Current.SelectedDeviceId = dev.Id;

            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            bt.ReadyAddresses.Add(addr);
            var clock = new ControlledClock();
            var executed = new List<ButtonAction>();
            ForegroundApplication? activeForeground = new ForegroundApplication(100, notepadExe, null, 0x1001);
            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Action))
            {
                ScheduleButtonGestureForTest = clock.Schedule,
                CaptureForegroundApplicationForTest = () => activeForeground
            };

            // 1. Start hold-repeat in Notepad (generic mapping), then switch foreground to Chrome (DirectPassthrough override).
            vm.HandleDeviceButton(addr, RemoteButton.Right, true);
            Assert.Equal([ButtonAction.ArrowRight], executed);
            clock.AdvanceTo(350);
            Assert.Equal(2, executed.Count);

            activeForeground = new ForegroundApplication(200, chromeExe, null, 0x2002);
            clock.AdvanceTo(800);
            Assert.Equal(2, executed.Count);
            vm.HandleDeviceButton(addr, RemoteButton.Right, false);

            // 2. Start long-press in Chrome with a mapped app override, then switch foreground to Notepad.
            dev.ApplicationButtonProfiles[0].Overrides[0] = new ButtonMapping
            {
                Button = RemoteButton.Right,
                SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Copy },
                LongPress = new ConfiguredButtonAction { Action = ButtonAction.Paste }
            };
            executed.Clear();
            activeForeground = new ForegroundApplication(200, chromeExe, null, 0x2002);
            vm.HandleDeviceButton(addr, RemoteButton.Right, true);
            clock.AdvanceTo(1000);
            activeForeground = new ForegroundApplication(100, notepadExe, null, 0x1001);
            clock.AdvanceTo(1600);
            Assert.Empty(executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    private sealed class TwoHogpRemotes : IDisposable
    {
        public const ulong First = 0x112233445501;
        public const ulong Second = 0x112233445502;
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"hogp-pair-{Guid.NewGuid():N}.json");
        public TestBluetoothManager Bluetooth { get; } = new() { IsConnected = true, IsReady = true };
        public ConfigService Config { get; }
        public MainViewModel Vm { get; }
        public List<ushort> Releases { get; } = [];
        public List<ButtonAction> Actions { get; } = [];

        public TwoHogpRemotes()
        {
            Config = new ConfigService(_path);
            var config = Config;
            foreach (ulong address in new[] { First, Second })
            {
                config.Current.Devices.Add(new RemoteDevice
                {
                    Id = $"{address:X12}", BluetoothAddress = address, Name = "Chromecast Remote",
                    ModelType = RemoteModelType.GoogleG9N9N,
                    Mappings =
                    [
                        new ButtonMapping { Button = RemoteButton.Ok, SingleClick = ConfiguredButtonAction.DirectPassthrough },
                        new ButtonMapping
                        {
                            Button = RemoteButton.Up,
                            SingleClick = new() { Action = address == First ? ButtonAction.Copy : ButtonAction.Paste },
                            LongPress = new() { Action = ButtonAction.PlayPause }
                        }
                    ]
                });
                Bluetooth.ReadyAddresses.Add(address);
            }
            config.Current.SelectedDeviceId = config.Current.Devices[0].Id;
            Vm = new MainViewModel(config, Bluetooth, action => Actions.Add(action.Action))
            {
                SendDirectPassthroughKeyForTest = (key, up) =>
                {
                    if (up) Releases.Add(key);
                    return true;
                }
            };
        }

        public void Dispose()
        {
            Vm.Dispose();
            File.Delete(_path);
            File.Delete(_path + ".bak");
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Hogp_SameOutputKeyStaysDownUntilBothRemotesRelease(bool releaseFirstOwner)
    {
        using var pair = new TwoHogpRemotes();
        pair.Vm.OnWudfHogpReport(TwoHogpRemotes.First, [7]);
        pair.Vm.OnWudfHogpReport(TwoHogpRemotes.Second, [7]);
        pair.Vm.OnWudfHogpReport(releaseFirstOwner ? TwoHogpRemotes.First : TwoHogpRemotes.Second, [0]);
        Assert.Empty(pair.Releases);
        pair.Vm.OnWudfHogpReport(releaseFirstOwner ? TwoHogpRemotes.Second : TwoHogpRemotes.First, [0]);
        Assert.Equal([(ushort)0x20], pair.Releases);
        Assert.Empty(pair.Actions);
    }

    [Fact]
    public void Hogp_ForcedReleaseCancelsOnlyTheAffectedRemoteWithoutFiringATap()
    {
        using var pair = new TwoHogpRemotes();
        var clock = new ControlledClock();
        pair.Vm.ScheduleButtonGestureForTest = clock.Schedule;
        byte[] up = [3, 0, 0, 0, 0, 0, 0, 0];
        pair.Vm.OnWudfHogpReport(TwoHogpRemotes.First, up);
        pair.Vm.OnWudfHogpReport(TwoHogpRemotes.Second, up);
        pair.Vm.OnWudfHogpReleaseAll(TwoHogpRemotes.First);
        pair.Vm.OnWudfHogpReleaseAll(TwoHogpRemotes.First);
        Assert.Empty(pair.Actions);
        pair.Vm.OnWudfHogpReport(TwoHogpRemotes.Second, new byte[8]);
        clock.AdvanceTo(1000);
        Assert.Equal([ButtonAction.Paste], pair.Actions);
    }

    [Fact]
    public void Hogp_DisconnectAndLateReportDoNotAffectPeerOrNextSession()
    {
        using var pair = new TwoHogpRemotes();
        const ulong a = TwoHogpRemotes.First, b = TwoHogpRemotes.Second;
        pair.Vm.OnWudfHogpReport(a, [7]);
        pair.Vm.OnWudfHogpReport(b, [7]);
        pair.Bluetooth.ReadyAddresses.Remove(a);
        pair.Bluetooth.RaiseConnectionStatusChanged(false, "Chromecast Remote", a);
        pair.Vm.OnWudfHogpReport(a, [7]);
        Assert.Empty(pair.Releases);
        pair.Vm.OnWudfHogpReport(b, [0]);
        Assert.Equal([(ushort)0x20], pair.Releases);

        pair.Bluetooth.ReadyAddresses.Add(a);
        pair.Bluetooth.RaiseConnectionStatusChanged(true, "Chromecast Remote", a);
        pair.Vm.OnWudfHogpReport(a, [7]);
        pair.Vm.OnWudfHogpReport(a, [0]);
        Assert.Equal([(ushort)0x20, (ushort)0x20], pair.Releases);
    }

    [Theory]
    [InlineData("modal")]
    [InlineData("navigate")]
    [InlineData("activate")]
    public void Hogp_EnteringPreviewEndsSharedRepeatEvenIfReleasesAreSuppressed(string transition)
    {
        using var pair = new TwoHogpRemotes();
        if (transition == "activate") pair.Vm.Navigate("Mapping");
        pair.Vm.OnWudfHogpReport(TwoHogpRemotes.First, [7]);
        pair.Vm.OnWudfHogpReport(TwoHogpRemotes.Second, [7]);
        Assert.Empty(pair.Releases);

        if (transition == "modal") pair.Vm.IsModalConfirmationOpen = true;
        else
        {
            pair.Vm.IsMainWindowActive = true;
            if (transition == "navigate") pair.Vm.Navigate("Mapping");
        }

        Assert.Equal([(ushort)0x20], pair.Releases);
        pair.Vm.OnWudfHogpReport(TwoHogpRemotes.First, [0]);
        pair.Vm.OnWudfHogpReport(TwoHogpRemotes.Second, [0]);
        Assert.Single(pair.Releases);
        Assert.Empty(pair.Actions);
    }

    public static IEnumerable<object[]> WudfHogpHardwareVariantReports()
    {
        // G9N9N 8-byte indexed HOGP report (index 3 = Up) and 1-byte short report (index 7 = Ok).
        yield return [RemoteModelType.GoogleG9N9N, "Chromecast Remote", "0300000000000000", "0000000000000000", RemoteButton.Up];
        yield return [RemoteModelType.GoogleG9N9N, "Chromecast Remote", "07", "00", RemoteButton.Ok];
        // GY3LE 8-byte indexed report (index 17 = Custom on GY3LE) and 3-byte Consumer usage (0x0089).
        yield return [RemoteModelType.GoogleGY3LE, "Google TV Remote", "1100000000000000", "0000000000000000", RemoteButton.Custom];
        yield return [RemoteModelType.GoogleGY3LE, "Google TV Remote", "028900", "000000", RemoteButton.Custom];
        // ZTKA-IR57 Report ID 2 compact key (0x0001 = Up) and Report ID 1 6-byte volume (0x01 = VolumeUp).
        yield return [RemoteModelType.GoogleZTKAIR57, "Google TV Remote", "020100", "020000", RemoteButton.Up];
        yield return [RemoteModelType.GoogleZTKAIR57, "Google TV Remote", "01010000000000", "01000000000000", RemoteButton.VolumeUp];
        // T1 System Control (0x03, 0x01 = Power), Consumer (0x00E9 = VolumeUp), and 9-byte keyboard (0x65 = Menu).
        yield return [RemoteModelType.T1Remote, "T1 Remote", "0301", "0300", RemoteButton.Power];
        yield return [RemoteModelType.T1Remote, "T1 Remote", "02E900", "020000", RemoteButton.VolumeUp];
        yield return [RemoteModelType.T1Remote, "T1 Remote", "010000650000000000", "010000000000000000", RemoteButton.Menu];
    }

    [Theory]
    [MemberData(nameof(WudfHogpHardwareVariantReports))]
    public void WudfHogpReport_DispatchesMappedButtonForEveryHardwareVariant(
        RemoteModelType modelType, string name, string pressHex, string releaseHex, RemoteButton expected)
    {
        string path = Path.Combine(Path.GetTempPath(), $"hogp-variant-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            const ulong addr = 0x4754514C6FCC;
            var device = new RemoteDevice
            {
                Id = "HOGP_VARIANT",
                BluetoothAddress = addr,
                Name = name,
                ModelType = modelType,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = expected,
                        SingleClick = new ConfiguredButtonAction
                        {
                            Action = ButtonAction.TextSnippet,
                            Text = $"{modelType}:{expected}"
                        }
                    }
                ]
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = addr };
            bt.ReadyAddresses.Add(addr);
            var executed = new List<string?>();
            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Text));
            byte[] press = Convert.FromHexString(pressHex);
            byte[] release = Convert.FromHexString(releaseHex);

            // Repeated identical HOGP frames must not re-trigger a held button; release clears the held state.
            vm.OnWudfHogpReport(addr, press);
            vm.OnWudfHogpReport(addr, press);
            vm.OnWudfHogpReport(addr, release);
            vm.OnWudfHogpReport(addr, press);
            vm.OnWudfHogpReport(addr, release);

            Assert.Equal([$"{modelType}:{expected}", $"{modelType}:{expected}"], executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void WudfHogpReport_IsolatesHeldButtonsAcrossReportGroups_AndDispatchesVoiceHold()
    {
        string path = Path.Combine(Path.GetTempPath(), $"hogp-group-isolation-{Guid.NewGuid():N}.json");
        try
        {
            const ulong addr = 0x961B5CF862EB;
            var config = new ConfigService(path);
            var device = new RemoteDevice
            {
                Id = "T1_GROUP",
                BluetoothAddress = addr,
                Name = "T1 Remote",
                ModelType = RemoteModelType.T1Remote,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Menu,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "menu-click" },
                        LongPress = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "menu-long" }
                    },
                    new ButtonMapping
                    {
                        Button = RemoteButton.VolumeUp,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.TextSnippet, Text = "vol-up" }
                    }
                ]
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = addr };
            bt.ReadyAddresses.Add(addr);
            var clock = new ControlledClock();
            var executed = new List<string?>();
            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Text))
            {
                ScheduleButtonGestureForTest = clock.Schedule
            };

            // Verify distinct report groups for Keyboard (1), Consumer (2), and SystemControl (3).
            byte[] kbdMenuDown = Convert.FromHexString("010000650000000000");
            byte[] kbdRelease = Convert.FromHexString("010000000000000000");
            byte[] consumerVolUp = Convert.FromHexString("02E900");
            byte[] consumerRelease = Convert.FromHexString("020000");
            byte[] systemPower = Convert.FromHexString("0301");
            Assert.Equal((byte)1, MainViewModel.ResolveHogpReportGroup(RemoteModelType.T1Remote, kbdMenuDown));
            Assert.Equal((byte)2, MainViewModel.ResolveHogpReportGroup(RemoteModelType.T1Remote, consumerVolUp));
            Assert.Equal((byte)3, MainViewModel.ResolveHogpReportGroup(RemoteModelType.T1Remote, systemPower));
            Assert.Equal((byte)1, MainViewModel.ResolveHogpReportGroup(RemoteModelType.GoogleTVG10, [1, 0x41, 0, 0]));
            Assert.Equal((byte)2, MainViewModel.ResolveHogpReportGroup(RemoteModelType.GoogleTVG10, [2, 0x80, 0, 0]));
            Assert.Equal((byte)2, MainViewModel.ResolveHogpReportGroup(RemoteModelType.GoogleTVG10, [2, 0x00, 0, 0]));
            Assert.Equal((byte)0, MainViewModel.ResolveHogpReportGroup(RemoteModelType.GoogleTVG10, [2, 0x42, 0, 0]));

            // Hold Keyboard Menu (group 1), then press & release Consumer VolumeUp (group 2):
            // Consumer release must NOT prematurely release Keyboard Menu, so Menu still completes LongPress.
            vm.OnWudfHogpReport(addr, kbdMenuDown);
            vm.OnWudfHogpReport(addr, consumerVolUp);
            vm.OnWudfHogpReport(addr, consumerRelease);
            Assert.Equal(["vol-up"], executed);

            clock.AdvanceTo(700);
            Assert.Equal(["vol-up", "menu-long"], executed);
            vm.OnWudfHogpReport(addr, kbdRelease);

            // Voice search replaces VolumeUp without an intervening release.
            vm.OnWudfHogpReport(addr, consumerVolUp);
            vm.OnWudfHogpReport(addr, [0x21, 0x02]);
            Assert.Equal(["vol-up", "menu-long", "vol-up"], executed);
            vm.OnWudfHogpReport(addr, consumerRelease);

            // Keyboard Voice hold (0xAA) sets VoiceHoldPressed without adding to Buttons and must trigger voice.
            byte[] kbdVoiceDown = Convert.FromHexString("010000AA0000000000");
            vm.OnWudfHogpReport(addr, kbdVoiceDown);
            vm.OnWudfHogpReport(addr, kbdRelease);
            Assert.Equal(1, bt.StartVoiceSessionCount);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void WudfHogpReport_T1VoiceSearch_TracksPressReleaseAllAndDisposeCleanup()
    {
        string path = Path.Combine(Path.GetTempPath(), $"wudf-hogp-t1-voice-search-{Guid.NewGuid():N}.json");
        try
        {
            const ulong addr = 0x112233445577;
            var config = new ConfigService(path);
            var device = new RemoteDevice
            {
                Id = "t1_voice_search_hogp",
                BluetoothAddress = addr,
                Name = "T1-Remote",
                ModelType = RemoteModelType.T1Remote
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = addr };
            bt.ReadyAddresses.Add(addr);
            var vm = new MainViewModel(config, bt);
            try
            {
                byte[] hogpVoiceDown = [0x21, 0x02];
                byte[] hogpConsumerRelease = [0x00, 0x00];
                byte[] hogpUnknownConsumer = [0x99, 0x02];

                // 2B HOGP press fires once (duplicate press while held is ignored), 2B zero frame releases.
                vm.OnWudfHogpReport(addr, hogpVoiceDown);
                vm.OnWudfHogpReport(addr, hogpVoiceDown);
                vm.OnWudfHogpReport(addr, hogpConsumerRelease);
                vm.OnWudfHogpReport(addr, hogpConsumerRelease);

                // Unrecognized Consumer report (group 2) still clears held voice-search state.
                vm.OnWudfHogpReport(addr, hogpVoiceDown);
                vm.OnWudfHogpReport(addr, hogpUnknownConsumer);

                // OnWudfHogpReleaseAll clears held voice-search state even when no other buttons are held.
                vm.OnWudfHogpReport(addr, hogpVoiceDown);
                vm.OnWudfHogpReleaseAll(addr);

                // Dispose (DisposeWudfTapReceivers) clears any remaining held voice-search state.
                vm.OnWudfHogpReport(addr, hogpVoiceDown);
            }
            finally
            {
                vm.Dispose();
            }

            Assert.Equal(
                [
                    (addr, true, HidVoiceSearchSource.WudfTap),
                    (addr, false, HidVoiceSearchSource.WudfTap),
                    (addr, true, HidVoiceSearchSource.WudfTap),
                    (addr, false, HidVoiceSearchSource.WudfTap),
                    (addr, true, HidVoiceSearchSource.WudfTap),
                    (addr, false, HidVoiceSearchSource.WudfTap),
                    (addr, true, HidVoiceSearchSource.WudfTap),
                    (addr, false, HidVoiceSearchSource.WudfTap)
                ],
                bt.HidVoiceSearchFallbackCalls);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task DirectPassthrough_StopsAutomaticallyOnWatchdogExpiryAndForegroundSwitch()
    {
        string path = Path.Combine(Path.GetTempPath(), $"passthrough-watchdog-{Guid.NewGuid():N}.json");
        try
        {
            const ulong addr = 0x4754514C6FCC;
            const string chromeExe = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
            const string notepadExe = @"C:\Windows\System32\notepad.exe";
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "g9_watchdog",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Right,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough }
                    }
                ],
                ApplicationButtonProfiles =
                [
                    new ApplicationButtonProfile
                    {
                        ExecutablePath = chromeExe,
                        Overrides =
                        [
                            new ButtonMapping
                            {
                                Button = RemoteButton.Right,
                                SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Copy }
                            }
                        ]
                    }
                ]
            };
            config.Current.Devices.Add(dev);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            bt.ReadyAddresses.Add(addr);

            long now = 1000;
            ForegroundApplication? fg = new ForegroundApplication(100, notepadExe, null, 0x1001);
            var keyUp = new TaskCompletionSource<ushort>(TaskCreationOptions.RunContinuationsAsynchronously);
            var events = new List<(ushort Vk, bool IsUp)>();
            using var vm = new MainViewModel(config, bt, _ => { })
            {
                GetTickCount64ForTest = () => now,
                CaptureForegroundApplicationForTest = () => fg,
                DirectPassthroughInitialRepeatMsForTest = 20,
                DirectPassthroughRepeatIntervalMsForTest = 20,
                DirectPassthroughMaxHoldMsForTest = 100,
                SendDirectPassthroughKeyForTest = (vk, isUp) =>
                {
                    lock (events) events.Add((vk, isUp));
                    if (isUp) keyUp.TrySetResult(vk);
                    return true;
                }
            };

            // 1. Watchdog expiry automatically emits KeyUp even if physical release is lost.
            vm.HandleDeviceButton(addr, RemoteButton.Right, true);
            now += 150;
            Assert.Equal((ushort)0x27, await keyUp.Task.WaitAsync(TimeSpan.FromSeconds(2)));
            vm.HandleDeviceButton(addr, RemoteButton.Right, false);

            // 2. Switching foreground to an app where Right is mapped (not DirectPassthrough) stops repeat & emits KeyUp.
            keyUp = new TaskCompletionSource<ushort>(TaskCreationOptions.RunContinuationsAsynchronously);
            now += 100;
            vm.HandleDeviceButton(addr, RemoteButton.Right, true);
            fg = new ForegroundApplication(200, chromeExe, null, 0x2002);
            Assert.Equal((ushort)0x27, await keyUp.Task.WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Theory]
    [InlineData(RemoteModelType.GoogleG9N9N)]
    [InlineData(RemoteModelType.GoogleGY3LE)]
    [InlineData(RemoteModelType.GoogleZTKAIR57)]
    public void DirectPassthrough_ConsumerPageRemotesWorkOnRawInputAndHidReaderFallback(RemoteModelType model)
    {
        string path = Path.Combine(Path.GetTempPath(), $"consumer-fallback-{Guid.NewGuid():N}.json");
        try
        {
            const ulong addr = 0x4754514C6FCC;
            var config = new ConfigService(path);
            var dev = new RemoteDevice
            {
                Id = "consumer_remote",
                BluetoothAddress = addr,
                Name = "Google TV Remote",
                ModelType = model,
                Mappings =
                [
                    new ButtonMapping
                    {
                        Button = RemoteButton.Right,
                        SingleClick = new ConfiguredButtonAction { Action = ButtonAction.DirectPassthrough }
                    }
                ]
            };
            config.Current.Devices.Add(dev);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            bt.ReadyAddresses.Add(addr);

            var directKeys = new List<(ushort Vk, bool IsUp)>();
            var executed = new List<ButtonAction>();
            using var vm = new MainViewModel(config, bt, a => executed.Add(a.Action))
            {
                SendDirectPassthroughKeyForTest = (vk, isUp) => { directKeys.Add((vk, isUp)); return true; }
            };

            vm.HandleDeviceButton(addr, RemoteButton.Right, true, MainViewModel.InputSource.RawInput);
            vm.HandleDeviceButton(addr, RemoteButton.Right, false, MainViewModel.InputSource.RawInput);

            Assert.Equal([((ushort)0x27, false), ((ushort)0x27, true)], directKeys);
            Assert.Empty(executed);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void CustomShortcutSequence_ExecutesBothStepsAbortsOnFailureAndSupersedesPendingDelay()
    {
        string path = Path.Combine(Path.GetTempPath(), $"shortcut-seq-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true };
            var sentShortcuts = new List<string>();
            var scheduled = new List<(int DelayMs, Action Callback, bool Cancelled)>();
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                SendShortcutClickForTest = shortcut =>
                {
                    sentShortcuts.Add(shortcut);
                    return true;
                },
                ScheduleShortcutSequenceForTest = (delayMs, callback) =>
                {
                    int index = scheduled.Count;
                    scheduled.Add((delayMs, callback, false));
                    return () =>
                    {
                        var entry = scheduled[index];
                        scheduled[index] = (entry.DelayMs, entry.Callback, true);
                    };
                }
            };
            vm.GeneralVm.HideAllActionFeedback = false;
            vm.GeneralVm.HideSuccessActionFeedback = false;

            // Missing Step 2 fails synchronously without sending Step 1.
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Right, new ConfiguredButtonAction
            {
                Action = ButtonAction.CustomShortcutSequence,
                Shortcut = "Ctrl+Shift+D"
            });
            Assert.Empty(sentShortcuts);
            Assert.Equal(ActionFeedbackKind.Failure, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            Assert.Equal(AppLocalization.Get("Feedback_ShortcutSequence_Unconfigured"),
                vm.ActionFeedbackCenter.CurrentPresentation?.Message);
            vm.ActionFeedbackCenter.Dismiss();

            // Zero delay runs both steps synchronously, ignores UsbIpKeyboard delivery, and omits "0ms" from HUD.
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Right, new ConfiguredButtonAction
            {
                Action = ButtonAction.CustomShortcutSequence,
                Shortcut = "Ctrl+Shift+D",
                SecondaryShortcut = "RAlt",
                SecondaryShortcutDelayMs = 0,
                DeliveryMode = ShortcutDeliveryMode.UsbIpKeyboard
            });
            Assert.Equal(["Ctrl+Shift+D", "RAlt"], sentShortcuts);
            Assert.Equal(ActionFeedbackKind.Success, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            Assert.DoesNotContain("0ms", vm.ActionFeedbackCenter.CurrentPresentation?.Title);
            vm.ActionFeedbackCenter.Dismiss();

            // Step 1 failure aborts before running or scheduling Step 2.
            sentShortcuts.Clear();
            vm.SendShortcutClickForTest = shortcut =>
            {
                sentShortcuts.Add(shortcut);
                return false;
            };
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Right, new ConfiguredButtonAction
            {
                Action = ButtonAction.CustomShortcutSequence,
                Shortcut = "Ctrl+Shift+D",
                SecondaryShortcut = "RAlt",
                SecondaryShortcutDelayMs = 50
            });
            Assert.Equal(["Ctrl+Shift+D"], sentShortcuts);
            Assert.Empty(scheduled);
            Assert.Equal(ActionFeedbackKind.Failure, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            vm.ActionFeedbackCenter.Dismiss();

            // Positive delay sends Step 1 immediately, defers HUD until Step 2 completes, and includes delay in title.
            sentShortcuts.Clear();
            vm.SendShortcutClickForTest = shortcut =>
            {
                sentShortcuts.Add(shortcut);
                return true;
            };
            var delayed = new ConfiguredButtonAction
            {
                Action = ButtonAction.CustomShortcutSequence,
                Shortcut = "Ctrl+Shift+D",
                SecondaryShortcut = "RAlt",
                SecondaryShortcutDelayMs = 50
            };
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Right, delayed);
            Assert.Equal(["Ctrl+Shift+D"], sentShortcuts);
            Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);
            var firstScheduled = Assert.Single(scheduled);
            Assert.Equal(50, firstScheduled.DelayMs);
            firstScheduled.Callback();
            Assert.Equal(["Ctrl+Shift+D", "RAlt"], sentShortcuts);
            Assert.Equal(ActionFeedbackKind.Success, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            Assert.Contains("50ms", vm.ActionFeedbackCenter.CurrentPresentation?.Title);
            vm.ActionFeedbackCenter.Dismiss();

            // Retriggering cancels/supersedes the prior pending Step 2 without showing a false failure banner.
            sentShortcuts.Clear();
            scheduled.Clear();
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Right, delayed);
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Right, delayed);
            Assert.Equal(2, scheduled.Count);
            Assert.True(scheduled[0].Cancelled);
            Assert.False(scheduled[1].Cancelled);
            Assert.Equal(["Ctrl+Shift+D", "Ctrl+Shift+D"], sentShortcuts);
            scheduled[0].Callback();
            Assert.Equal(["Ctrl+Shift+D", "Ctrl+Shift+D"], sentShortcuts);
            Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);
            scheduled[1].Callback();
            Assert.Equal(["Ctrl+Shift+D", "Ctrl+Shift+D", "RAlt"], sentShortcuts);
            Assert.Equal(ActionFeedbackKind.Success, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            vm.ActionFeedbackCenter.Dismiss();

            // Step 2 failure surfaces failure HUD.
            sentShortcuts.Clear();
            scheduled.Clear();
            vm.SendShortcutClickForTest = shortcut =>
            {
                sentShortcuts.Add(shortcut);
                return shortcut != "RAlt";
            };
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Right, delayed);
            scheduled[0].Callback();
            Assert.Equal(ActionFeedbackKind.Failure, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);
            vm.ActionFeedbackCenter.Dismiss();

            // Entering Mapping preview or opening a modal cancels pending Step 2 immediately.
            sentShortcuts.Clear();
            scheduled.Clear();
            vm.SendShortcutClickForTest = shortcut =>
            {
                sentShortcuts.Add(shortcut);
                return true;
            };
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Right, delayed);
            Assert.Single(scheduled);
            Assert.False(scheduled[0].Cancelled);
            vm.IsModalConfirmationOpen = true;
            Assert.True(scheduled[0].Cancelled);
            scheduled[0].Callback();
            Assert.Equal(["Ctrl+Shift+D"], sentShortcuts);
            Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);
            vm.IsModalConfirmationOpen = false;

            // Disconnect before Step 2 runs cancels Step 2 cleanly.
            sentShortcuts.Clear();
            scheduled.Clear();
            vm.ExecuteButtonAction(bt.ConnectedDeviceAddress, RemoteButton.Right, delayed);
            bt.IsConnected = false;
            scheduled[0].Callback();
            Assert.Equal(["Ctrl+Shift+D"], sentShortcuts);
            Assert.Null(vm.ActionFeedbackCenter.CurrentPresentation);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public void WudfForcedButtonRelease_CancelsPendingGestureAndPassthroughWithoutFiringClick()
    {
        using var pair = new TwoHogpRemotes();
        var clock = new ControlledClock();
        pair.Vm.ScheduleButtonGestureForTest = clock.Schedule;

        // First remote holds Up (with SingleClick + LongPress) via WudfTap; second holds Up via HidReader.
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Up, true, MainViewModel.InputSource.WudfTap);
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.Second, RemoteButton.Up, true, MainViewModel.InputSource.HidReader);

        pair.Vm.OnWudfForcedButtonRelease(TwoHogpRemotes.First, RemoteButton.Up, isKeyboard: true, reason: "intercept_expired:lease_timeout");
        // Forced release from WudfTap must not cancel a press owned by HidReader.
        pair.Vm.OnWudfForcedButtonRelease(TwoHogpRemotes.Second, RemoteButton.Up, isKeyboard: true, reason: "intercept_expired:lease_timeout");
        Assert.Empty(pair.Actions);

        // Releasing second remote commits its click; first remote stays canceled.
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.Second, RemoteButton.Up, false, MainViewModel.InputSource.HidReader);
        clock.AdvanceTo(1000);
        Assert.Equal([ButtonAction.Paste], pair.Actions);

        // First remote's next normal tap still works.
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Up, true, MainViewModel.InputSource.WudfTap);
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Up, false, MainViewModel.InputSource.WudfTap);
        Assert.Equal([ButtonAction.Paste, ButtonAction.Copy], pair.Actions);
    }

    [Theory]
    [InlineData("RawInput")]
    [InlineData("HidReader")]
    public async Task NativePressBeforeWudfActivation_AllowsOwnerReleaseAndStopsRepeat(string nativeSourceName)
    {
        var nativeSource = Enum.Parse<MainViewModel.InputSource>(nativeSourceName);
        using var pair = new TwoHogpRemotes();
        var clock = new ControlledClock();
        pair.Vm.ScheduleButtonGestureForTest = clock.Schedule;

        var firstDevice = pair.Config.Current.Devices.Single(d => d.BluetoothAddress == TwoHogpRemotes.First);
        firstDevice.Mappings.Single(m => m.Button == RemoteButton.Up)
            .SetConfiguredAction(ButtonTrigger.LongPress, new ConfiguredButtonAction { Action = ButtonAction.RepeatSingleClick });

        using var receiver = new WudfHidTapReceiver();
        var target = new WudfTapTargetConfig(TwoHogpRemotes.First, new string('1', 32), true);
        Assert.True(receiver.StartServer(target));
        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync("127.0.0.1", receiver.ListenPort);
        using var writer = new StreamWriter(client.GetStream(), new System.Text.UTF8Encoding(false)) { AutoFlush = true };
        using var reader = new StreamReader(client.GetStream(), System.Text.Encoding.UTF8);

        // Press held on native channel before WUDF activates.
        // RepeatSingleClick fires Copy immediately on press; Second has SingleClick=Paste, LongPress=PlayPause.
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Up, true, nativeSource);
        Assert.Equal([ButtonAction.Copy], pair.Actions);
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.Second, RemoteButton.Up, true, MainViewModel.InputSource.HidReader);
        Assert.Equal([ButtonAction.Copy], pair.Actions);

        // Activate WUDF receiver for first remote only.
        await writer.WriteLineAsync(System.Text.Json.JsonSerializer.Serialize(new
        {
            kind = "ready",
            token = receiver.SessionTokenForTest,
            pid = 4200,
            hook_installed = true,
            protocol = WudfGadgetScript.InterceptProtocolVersion
        }));
        _ = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(receiver.IsActive);
        pair.Vm.WudfTapReceiverOverrideForTest = addr => addr == TwoHogpRemotes.First ? receiver : null;

        // Release both before the 350ms repeat / 550ms long-press thresholds.
        // First remote's owner release must still pass through even while WUDF is active.
        clock.AdvanceTo(200);
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Up, false, nativeSource);
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.Second, RemoteButton.Up, false, MainViewModel.InputSource.HidReader);
        Assert.Equal([ButtonAction.Copy, ButtonAction.Paste], pair.Actions);

        // Advancing past repeat threshold must produce no further Copy repeats.
        clock.AdvanceTo(2000);
        Assert.Equal([ButtonAction.Copy, ButtonAction.Paste], pair.Actions);

        // Next press on native source is suppressed while WUDF tap is active.
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Up, true, nativeSource);
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Up, false, nativeSource);
        clock.AdvanceTo(4000);
        Assert.Equal([ButtonAction.Copy, ButtonAction.Paste], pair.Actions);

        // Next press via WUDF works normally.
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Up, true, MainViewModel.InputSource.WudfTap);
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Up, false, MainViewModel.InputSource.WudfTap);
        Assert.Equal([ButtonAction.Copy, ButtonAction.Paste, ButtonAction.Copy], pair.Actions);
    }

    [Fact]
    public void CancelActivePressesForSources_StopsRepeatWithoutFiringClickAndPreservesPeer()
    {
        using var pair = new TwoHogpRemotes();
        var clock = new ControlledClock();
        pair.Vm.ScheduleButtonGestureForTest = clock.Schedule;

        var firstDevice = pair.Config.Current.Devices.Single(d => d.BluetoothAddress == TwoHogpRemotes.First);
        firstDevice.Mappings.Single(m => m.Button == RemoteButton.Up)
            .SetConfiguredAction(ButtonTrigger.LongPress, new ConfiguredButtonAction { Action = ButtonAction.RepeatSingleClick });

        // RepeatSingleClick fires Copy immediately on press.
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Up, true, MainViewModel.InputSource.RawInput);
        Assert.Equal([ButtonAction.Copy], pair.Actions);
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.Second, RemoteButton.Up, true, MainViewModel.InputSource.RawInput);

        // Simulate WUDF activation cancelling old native presses for the first remote only.
        pair.Vm.CancelActivePressesForSources(TwoHogpRemotes.First, MainViewModel.InputSource.RawInput, MainViewModel.InputSource.HidReader);

        // Release peer remote before the 550ms long-press threshold so it commits Paste.
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.Second, RemoteButton.Up, false, MainViewModel.InputSource.RawInput);
        Assert.Equal([ButtonAction.Copy, ButtonAction.Paste], pair.Actions);

        // Advancing the clock must not emit any repeat Copy from the canceled press.
        clock.AdvanceTo(5000);
        Assert.Equal([ButtonAction.Copy, ButtonAction.Paste], pair.Actions);

        // First remote's next WUDF press works cleanly.
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Up, true, MainViewModel.InputSource.WudfTap);
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Up, false, MainViewModel.InputSource.WudfTap);
        Assert.Equal([ButtonAction.Copy, ButtonAction.Paste, ButtonAction.Copy], pair.Actions);
    }

    [Fact]
    public void CancelActivePressesForSources_CancelsPendingLongPressWithoutFiringShortClick()
    {
        using var pair = new TwoHogpRemotes();
        var clock = new ControlledClock();
        pair.Vm.ScheduleButtonGestureForTest = clock.Schedule;

        // Default TwoHogpRemotes mapping: Up has SingleClick=Copy and LongPress=PlayPause.
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Up, true, MainViewModel.InputSource.RawInput);
        Assert.Empty(pair.Actions);

        pair.Vm.CancelActivePressesForSources(TwoHogpRemotes.First, MainViewModel.InputSource.RawInput, MainViewModel.InputSource.HidReader);
        clock.AdvanceTo(1000);
        Assert.Empty(pair.Actions);

        // Subsequent normal tap via WUDF still commits Copy.
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Up, true, MainViewModel.InputSource.WudfTap);
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Up, false, MainViewModel.InputSource.WudfTap);
        Assert.Equal([ButtonAction.Copy], pair.Actions);
    }

    [Theory]
    [InlineData(RemoteModelType.XiaomiRC003, G9N9NVoiceButtonMode.HoldToTalk, 1)]
    [InlineData(RemoteModelType.GoogleG9N9N, G9N9NVoiceButtonMode.HoldToTalk, 1)]
    [InlineData(RemoteModelType.GoogleG9N9N, G9N9NVoiceButtonMode.SmartToggle, 0)]
    [InlineData(RemoteModelType.T1Remote, G9N9NVoiceButtonMode.SmartToggle, 0)]
    [InlineData(RemoteModelType.G10SProBT, G9N9NVoiceButtonMode.SmartToggle, 0)]
    public void WudfForcedRelease_VoiceKey_StopsHoldToTalkOnlyWithoutToggling(
        RemoteModelType model,
        G9N9NVoiceButtonMode voiceMode,
        int expectedStops)
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-voice-force-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var device = new RemoteDevice
            {
                Id = "DEV_VOICE",
                Name = "Test Remote",
                BluetoothAddress = 0x1122334455AA,
                ModelType = model,
                VoiceButtonMode = voiceMode
            };
            config.Current.Devices.Add(device);
            config.Current.SelectedDeviceId = device.Id;

            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = device.BluetoothAddress
            };
            bt.ReadyAddresses.Add(device.BluetoothAddress);

            using var vm = new MainViewModel(config, bt);
            vm.HandleDeviceButton(device.BluetoothAddress, RemoteButton.Voice, true, MainViewModel.InputSource.WudfTap);
            Assert.Equal(1, bt.StartVoiceSessionCount);
            Assert.Equal(0, bt.StopVoiceSessionCount);

            vm.OnWudfForcedButtonRelease(device.BluetoothAddress, RemoteButton.Voice, isKeyboard: true, reason: "intercept_expired:lease_timeout");
            Assert.Equal(expectedStops, bt.StopVoiceSessionCount);

            // Duplicate forced release must not stop again.
            vm.OnWudfForcedButtonRelease(device.BluetoothAddress, RemoteButton.Voice, isKeyboard: true, reason: "client_disconnected");
            Assert.Equal(expectedStops, bt.StopVoiceSessionCount);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void WudfForcedRelease_VoiceKeyOnPeerRemote_DoesNotStopActiveRemoteVoiceSession()
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-voice-peer-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var remoteA = new RemoteDevice
            {
                Id = "A",
                Name = "Xiaomi Remote A",
                BluetoothAddress = 0x111111111111,
                ModelType = RemoteModelType.XiaomiRC003
            };
            var remoteB = new RemoteDevice
            {
                Id = "B",
                Name = "Xiaomi Remote B",
                BluetoothAddress = 0x222222222222,
                ModelType = RemoteModelType.XiaomiRC003
            };
            config.Current.Devices.Add(remoteA);
            config.Current.Devices.Add(remoteB);
            config.Current.SelectedDeviceId = remoteB.Id;

            var bt = new TestBluetoothManager
            {
                IsConnected = true,
                IsReady = true,
                ConnectedDeviceAddress = remoteB.BluetoothAddress
            };
            bt.ReadyAddresses.Add(remoteA.BluetoothAddress);
            bt.ReadyAddresses.Add(remoteB.BluetoothAddress);

            using var vm = new MainViewModel(config, bt);
            vm.HandleDeviceButton(remoteB.BluetoothAddress, RemoteButton.Voice, true, MainViewModel.InputSource.WudfTap);
            Assert.Equal(remoteB.BluetoothAddress, bt.VoiceDeviceAddress);

            vm.HandleDeviceButton(remoteA.BluetoothAddress, RemoteButton.Voice, true, MainViewModel.InputSource.WudfTap);
            vm.OnWudfForcedButtonRelease(remoteA.BluetoothAddress, RemoteButton.Voice, isKeyboard: true, reason: "client_disconnected");

            Assert.Equal(0, bt.StopVoiceSessionCount);
            Assert.Equal(remoteB.BluetoothAddress, bt.VoiceDeviceAddress);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void WudfForcedRelease_ClearsCommonPhraseHeldButtonSoNextPressRoutesNormally()
    {
        using var pair = new TwoHogpRemotes();
        pair.Vm.CommonPhraseInserterForTest = new FakeCommonPhraseInserter();

        // Open common phrase overlay for First remote and press Back to dismiss (holds Back in CommonPhraseRouting).
        pair.Vm.ToggleCommonPhraseOverlay(TwoHogpRemotes.First);
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Back, true, MainViewModel.InputSource.WudfTap);
        Assert.Empty(pair.Actions);

        // Forced release clears _held for Back so the next normal Back press executes its mapped action.
        pair.Vm.OnWudfForcedButtonRelease(TwoHogpRemotes.First, RemoteButton.Back, isKeyboard: true, reason: "intercept_expired:lease_timeout");

        var firstDevice = pair.Config.Current.Devices.Single(d => d.BluetoothAddress == TwoHogpRemotes.First);
        firstDevice.Mappings.Add(new ButtonMapping
        {
            Button = RemoteButton.Back,
            SingleClick = new ConfiguredButtonAction { Action = ButtonAction.Escape }
        });
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Back, true, MainViewModel.InputSource.WudfTap);
        pair.Vm.HandleDeviceButton(TwoHogpRemotes.First, RemoteButton.Back, false, MainViewModel.InputSource.WudfTap);
        Assert.Equal([ButtonAction.Escape], pair.Actions);
    }

    [Theory]
    [InlineData(@"C:\Apps\notes.exe")]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe")]
    [InlineData(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe")]
    public void G9N9N_OkWheelCenterAndHoldsWorkGloballyAndInBrowsers(string foregroundExe)
    {
        string path = Path.Combine(Path.GetTempPath(), $"rb-g9-wheel-e2e-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            const ulong addr = 0x4754514C6FCC;
            var g9 = new RemoteDevice
            {
                Id = "g9",
                BluetoothAddress = addr,
                Name = "Chromecast Remote",
                ModelType = RemoteModelType.GoogleG9N9N,
                Mappings = RemoteDevice.CreateDefaultMappings(RemoteModelType.GoogleG9N9N)
            };
            g9.SeedDefaultApplicationProfiles();
            config.Current.Devices.Add(g9);
            config.Current.SelectedDeviceId = g9.Id;

            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = addr };
            bt.ReadyAddresses.Add(addr);
            var clock = new ControlledClock();
            var usb = new FakeUsbKeyboardSender();
            var openedUrls = new List<string?>();
            int overlayOpened = 0;
            int overlayClosed = 0;
            var fg = new ForegroundApplication(100, foregroundExe, null, 0x2001);

            // Run as non-admin so mapped shortcuts use the synchronous SendInput fake.
            // With admin + a ready USB/IP keyboard, DispatchUnifiedShortcutClick dispatches
            // via Task.Run(SendUsbIpShortcutAsync), racing with these synchronous assertions.
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => false,
                SendShortcutClickForTest = usb.SendClick,
                ScheduleButtonGestureForTest = clock.Schedule,
                CaptureForegroundApplicationForTest = () => fg,
                CommonPhraseInserterForTest = new FakeCommonPhraseInserter(),
                OpenUrlForTest = (url, _) =>
                {
                    openedUrls.Add(url);
                    return true;
                }
            };
            vm.RequestToggleShortcutWheelOverlay += (_, _) => overlayOpened++;
            vm.RequestCloseShortcutWheelOverlay += () => overlayClosed++;

            // Tap OK twice: first tap opens the wheel, second tap runs center OK URL once and consumes release.
            vm.HandleDeviceButton(addr, RemoteButton.Ok, true);
            vm.HandleDeviceButton(addr, RemoteButton.Ok, false);
            clock.AdvanceTo(500);
            Assert.Equal(1, overlayOpened);
            Assert.Equal(0, overlayClosed);
            Assert.Empty(openedUrls);

            vm.HandleDeviceButton(addr, RemoteButton.Ok, true);
            vm.HandleDeviceButton(addr, RemoteButton.Ok, false);
            clock.AdvanceTo(1000);
            Assert.Equal(1, overlayOpened);
            Assert.Equal(1, overlayClosed);
            Assert.Equal([ShortcutWheel.DefaultCenterUrl], openedUrls);
            Assert.Empty(usb.ClickCalls);

            // Hold OK sends Enter without opening the wheel.
            vm.HandleDeviceButton(addr, RemoteButton.Ok, true);
            clock.AdvanceTo(2000);
            vm.HandleDeviceButton(addr, RemoteButton.Ok, false);
            clock.AdvanceTo(2500);
            Assert.Equal(1, overlayOpened);
            Assert.Equal(["Enter"], usb.ClickCalls);

            // Tap Mute sends Enter; hold Mute sends Ctrl+Enter.
            usb.ClickCalls.Clear();
            vm.HandleDeviceButton(addr, RemoteButton.Mute, true);
            vm.HandleDeviceButton(addr, RemoteButton.Mute, false);
            clock.AdvanceTo(3000);
            vm.HandleDeviceButton(addr, RemoteButton.Mute, true);
            clock.AdvanceTo(4000);
            vm.HandleDeviceButton(addr, RemoteButton.Mute, false);
            clock.AdvanceTo(4500);
            Assert.Equal(["Enter", "Ctrl+Enter"], usb.ClickCalls);
            Assert.Equal(1, overlayOpened);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            string phrasesPath = CommonPhraseStore.ResolveDefaultPathForConfigDirectory(path);
            if (File.Exists(phrasesPath)) File.Delete(phrasesPath);
        }
    }

    [Fact]
    public async Task RunWudfHostRelocationCheckAsync_DetectsRelocatedAndExitedSharedHosts()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"rb-reloc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var config = new ConfigService(Path.Combine(tempDir, "config.json"));
            var bt = new TestBluetoothManager();
            ulong addr = 0x475451786AE0;
            Guid cid = Guid.Parse("32a636d9-4177-5400-a6b3-b34c7889acd3");
            var targets = new (ulong Address, Guid? ContainerId)[] { (addr, cid) };

            using var vm = new MainViewModel(config, bt)
            {
                WudfRelocationPollDelayMs = 5,
                WudfRelocationMaxAttempts = 4
            };

            // Case 1: Shared host relocated immediately to a new PID -> triggers resync.
            vm.TryFindWudfHostPidForTest = (_, _) => (true, 7890);
            vm.IsWudfHostProcessAliveForTest = _ => true;
            Assert.True(await vm.RunWudfHostRelocationCheckAsync(1056, targets, exclusiveTarget: null, "gadget_connect_timeout", isTimeout: true));

            // Case 2: Shared host exited and replacement PID appears on poll #2 -> triggers resync.
            int lookupCount = 0;
            vm.TryFindWudfHostPidForTest = (_, _) =>
            {
                lookupCount++;
                return lookupCount >= 3 ? (true, 8888) : (false, 0);
            };
            vm.IsWudfHostProcessAliveForTest = _ => false;
            Assert.True(await vm.RunWudfHostRelocationCheckAsync(1056, targets, exclusiveTarget: null, "client_disconnected", isTimeout: false));
            Assert.True(lookupCount >= 3);

            // Case 3: Shared host still alive on unchanged PID -> does not trigger resync loop.
            vm.TryFindWudfHostPidForTest = (_, _) => (true, 1056);
            vm.IsWudfHostProcessAliveForTest = _ => true;
            Assert.False(await vm.RunWudfHostRelocationCheckAsync(1056, targets, exclusiveTarget: null, "gadget_connect_timeout", isTimeout: true));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void VoiceToolLauncher_SkipsRunningMissingAndNonApplicationTools()
    {
        var launcher = new VoiceToolLauncher
        {
            Log = _ => { },
            IsRunning = names => names.Contains("Chatterfly", StringComparer.OrdinalIgnoreCase),
            LookupTarget = _ => null,
            LaunchTarget = (_, _) => Assert.Fail("Unexpected application launch")
        };

        var results = new List<VoiceToolLaunchOutcome>();
        foreach (var tool in new[]
        {
            TargetInputTool.Chatterfly,
            TargetInputTool.Typeless,
            TargetInputTool.WisprFlow,
            TargetInputTool.WeChatInput,
            TargetInputTool.DoubaoInput,
            TargetInputTool.WindowsDictation,
            TargetInputTool.Custom
        })
        {
            launcher.Prepare(tool, "startup", results.Add);
        }

        Assert.Equal(
            [
                VoiceToolLaunchOutcome.Available,
                VoiceToolLaunchOutcome.Missing,
                VoiceToolLaunchOutcome.Missing,
                VoiceToolLaunchOutcome.Available,
                VoiceToolLaunchOutcome.Available,
                VoiceToolLaunchOutcome.Available,
                VoiceToolLaunchOutcome.Available
            ],
            results);
    }

    [Fact]
    public void VoiceToolStartup_LaunchesOnceAndVoiceSessionDoesNotQueryProcesses()
    {
        const ulong address = 0x112233445566;
        string directory = Directory.CreateTempSubdirectory("rb-voice-tool-startup-").FullName;
        try
        {
            var config = new ConfigService(Path.Combine(directory, "config.json"));
            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = address };
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            var checks = new List<string>();
            var launches = 0;
            var logs = new List<string>();
            vm.VoiceToolLauncher.Log = logs.Add;
            vm.VoiceToolLauncher.IsRunning = names =>
            {
                checks.Add(string.Join(",", names));
                return false;
            };
            vm.VoiceToolLauncher.LookupTarget = _ => @"C:\Apps\Typeless.exe";
            vm.VoiceToolLauncher.LaunchTarget = (_, done) =>
            {
                launches++;
                done(true, null);
            };

            // Before onboarding completes, startup launch must not run.
            vm.PrepareStartupVoiceToolIfNeeded();
            Assert.Empty(checks);
            Assert.Equal(0, launches);

            Assert.True(config.TrySaveOnboarding(
                new InputToolConfig { Tool = TargetInputTool.Typeless, TriggerMode = VoiceTriggerMode.ClickToToggle, Shortcut = "Ctrl+Alt+V" },
                device: null,
                completed: true,
                out _));
            vm.PrepareStartupVoiceToolIfNeeded();
            vm.PrepareStartupVoiceToolIfNeeded();

            Assert.Equal("mode_index=0 tool=Typeless app=Typeless.exe", vm.VoiceModeDiagnostic);
            Assert.Contains(logs, line => line.Contains("reason=startup") && line.Contains("result=success"));
            Assert.Equal(["Typeless"], checks);
            Assert.Equal(1, launches);

            bt.RaiseVoiceSessionStarted(address);
            bt.RaiseVoiceSessionEnded(address);
            bt.RaiseVoiceSessionStarted(address);
            bt.RaiseVoiceSessionEnded(address);

            Assert.Equal(["Typeless"], checks);
            Assert.Equal(1, launches);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void VoiceModeSwitch_CoalescesPendingLaunchIgnoresStaleFailureAndLaunchesOnActiveRemoval()
    {
        const ulong address = 0x112233445566;
        string directory = Directory.CreateTempSubdirectory("rb-voice-tool-switch-").FullName;
        try
        {
            var config = new ConfigService(Path.Combine(directory, "config.json"));
            Assert.True(config.TrySaveOnboarding(
                new InputToolConfig { Tool = TargetInputTool.DoubaoInput, TriggerMode = VoiceTriggerMode.HoldToTalk, Shortcut = "RAlt" },
                device: null,
                completed: true,
                out _));
            config.Update(cfg => cfg.VoiceInputModes.Save(new VoiceInputMode
            {
                Tool = TargetInputTool.Typeless,
                TriggerMode = VoiceTriggerMode.ClickToToggle,
                Shortcut = "Ctrl+Alt+V"
            }, 1));

            var bt = new TestBluetoothManager { IsConnected = true, IsReady = true, ConnectedDeviceAddress = address };
            using var vm = new MainViewModel(config, bt)
            {
                IsAdministratorForTest = () => true,
                UsbKeyboardForTest = new FakeUsbKeyboardSender()
            };

            var logs = new List<string>();
            var checks = 0;
            var callbacks = new List<Action<bool, Exception?>>();
            vm.VoiceToolLauncher.Log = logs.Add;
            vm.VoiceToolLauncher.IsRunning = _ => { checks++; return false; };
            vm.VoiceToolLauncher.LookupTarget = _ => @"C:\Apps\Typeless.exe";
            vm.VoiceToolLauncher.LaunchTarget = (_, done) => callbacks.Add(done);

            foreach (int index in new[] { 1, 0, 1, 0 })
            {
                bt.RaiseVoiceSessionStarted(address);
                Assert.True(vm.SwitchVoiceInputMode(index));
                bt.RaiseVoiceSessionEnded(address);
            }

            Assert.Single(callbacks);
            string? titleBeforeStaleFailure = vm.ActionFeedbackCenter.CurrentPresentation?.Title;
            callbacks[0](false, new InvalidOperationException("fixture"));
            Assert.Equal(titleBeforeStaleFailure, vm.ActionFeedbackCenter.CurrentPresentation?.Title);
            Assert.Contains(logs, line => line.Contains("reason=mode_switch") && line.Contains("error_type=InvalidOperationException"));

            // Removing active mode 0 promotes mode 1 (Typeless) and launches it.
            Assert.True(vm.DeleteVoiceInputMode(0));
            Assert.Equal(2, callbacks.Count);
            callbacks[1](false, null);
            Assert.Equal(ActionFeedbackKind.Failure, vm.ActionFeedbackCenter.CurrentPresentation?.Kind);

            // Removing the last remaining mode must not check or launch again.
            int checksBeforeEmptyDelete = checks;
            Assert.True(vm.DeleteVoiceInputMode(0));
            Assert.Equal(checksBeforeEmptyDelete, checks);
            Assert.Equal(2, callbacks.Count);

            // Disposed MainViewModel ignores in-flight launch completion.
            Assert.True(config.TrySaveOnboarding(
                new InputToolConfig { Tool = TargetInputTool.Typeless, TriggerMode = VoiceTriggerMode.ClickToToggle, Shortcut = "Ctrl+Alt+V" },
                device: null,
                completed: true,
                out _));
            vm.PrepareSelectedVoiceTool("startup");
            Assert.Equal(3, callbacks.Count);
            var presentationBeforeDispose = vm.ActionFeedbackCenter.CurrentPresentation;
            vm.Dispose();
            callbacks[2](false, new InvalidOperationException("late"));
            Assert.Equal(presentationBeforeDispose, vm.ActionFeedbackCenter.CurrentPresentation);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void VoiceToolLauncher_SynchronousLaunchException_ReportsFailureAndClearsPendingState()
    {
        var logs = new List<string>();
        var outcomes = new List<VoiceToolLaunchOutcome>();
        int attempts = 0;
        var launcher = new VoiceToolLauncher
        {
            Log = logs.Add,
            IsRunning = _ => false,
            LookupTarget = _ => @"C:\Apps\Typeless.exe",
            LaunchTarget = (_, complete) =>
            {
                if (++attempts == 1)
                {
                    throw new InvalidOperationException("thread start failed");
                }

                complete(true, null);
            }
        };

        launcher.Prepare(TargetInputTool.Typeless, "startup", outcomes.Add);
        launcher.Prepare(TargetInputTool.Typeless, "mode_switch", outcomes.Add);

        Assert.Equal([VoiceToolLaunchOutcome.Failed, VoiceToolLaunchOutcome.Available], outcomes);
        Assert.Equal(2, attempts);
        Assert.Contains(logs, line => line.Contains("reason=startup") && line.Contains("result=failed") && line.Contains("error_type=InvalidOperationException"));
        Assert.Contains(logs, line => line.Contains("reason=mode_switch") && line.Contains("result=success"));
    }
}
