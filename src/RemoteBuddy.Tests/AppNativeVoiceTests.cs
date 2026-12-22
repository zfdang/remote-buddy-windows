// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Reflection;
using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Integrations;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Platform.Windows.Input;
using Xunit;

namespace RemoteBuddy.Tests;

public class AppNativeVoiceTests
{
    private sealed class StubFocus : IAppComposerFocus
    {
        public CapturedForegroundApp? ForegroundApp { get; set; }
        public bool IsForegroundResult { get; set; } = true;
        public int FocusCalls { get; private set; }
        public AppFocusTarget? LastFocusTarget { get; private set; }
        public AppFocusResult NextFocusResult { get; set; } = AppFocusResult.ComposerFocused;

        public CapturedForegroundApp? CaptureForeground() => ForegroundApp;

        public AppFocusTarget? Capture(AppConfig config) =>
            ForegroundApp is { } fg ? ((IAppComposerFocus)this).ResolveFocusTarget(fg, config) : null;

        public bool IsForeground(AppFocusTarget target) => IsForegroundResult;
        public bool IsForeground(nint window, uint processId) => IsForegroundResult;

        public Task<AppFocusResult> FocusAsync(AppFocusTarget target, Func<bool> isVoiceLive, CancellationToken cancellationToken)
        {
            FocusCalls++;
            LastFocusTarget = target;
            return Task.FromResult(NextFocusResult);
        }
    }

    private sealed class StubBluetooth : IBluetoothManager
    {
        public bool IsScanning => false;
        public bool IsConnected => true;
        public bool IsReady => true;
        public bool IsStreaming => VoiceDeviceAddress != 0;
        public ulong VoiceDeviceAddress { get; set; }
        public float CurrentGain { get; set; } = RemoteDevice.DefaultMicrophoneGain;
        public BluetoothSessionState SessionState => BluetoothSessionState.Idle;
        public string ConnectedDeviceName => "Stub Remote";
        public ulong ConnectedDeviceAddress => 1;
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

        public int StopVoiceSessionCount { get; private set; }
        public int AudioReleaseCount { get; private set; }

        public Action? CaptureVoiceAudioRelease(ulong address) => () => AudioReleaseCount++;

        public void RaiseVoiceSessionStarted(ulong addr)
        {
            VoiceDeviceAddress = addr;
            VoiceSessionStarted?.Invoke(addr);
        }

        public void RaiseVoiceSessionEnded(ulong addr)
        {
            VoiceDeviceAddress = 0;
            VoiceSessionEnded?.Invoke(addr);
        }

        public void StartScanning() { }
        public void StopScanning() { }
        public Task DiscoverPairedRemotesAsync() => Task.CompletedTask;
        public void StartScan() { }
        public void StopScan() { }
        public Task<bool> ConnectAsync(ulong bluetoothAddress) => Task.FromResult(true);
        public void Disconnect() { }
        public Task<bool> StartVoiceSessionAsync() => Task.FromResult(true);
        public Task<bool> StopVoiceSessionAsync()
        {
            StopVoiceSessionCount++;
            return Task.FromResult(true);
        }
        public Task<bool> StopVoiceSessionAsync(ulong address)
        {
            StopVoiceSessionCount++;
            return Task.FromResult(true);
        }
        public void Dispose() { }
    }

    private sealed class StubUsbKeyboardSender : IUsbKeyboardSender
    {
        public List<string> DownCalls { get; } = [];
        public List<string> ClickCalls { get; } = [];
        public int ReleaseCalls { get; private set; }
        public bool IsReady { get; set; } = true;

        public bool SendDown(string shortcut)
        {
            DownCalls.Add(shortcut);
            return true;
        }

        public bool Release()
        {
            ReleaseCalls++;
            return true;
        }

        public bool SendClick(string shortcut)
        {
            ClickCalls.Add(shortcut);
            return true;
        }

        public void Dispose() { }
    }

    private static string CreateTempConfigPath() =>
        Path.Combine(Path.GetTempPath(), $"rb-native-voice-{Guid.NewGuid():N}.json");

    private static void CleanupConfigPath(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
    }

    [Fact]
    public void CatalogPresetsAndChatGptCodexMatching_MatchExpectedDefaults()
    {
        string path = CreateTempConfigPath();
        try
        {
            var config = new ConfigService(path);
            var entries = AppIntegrationPolicy.GetUnifiedEntries(config.Current);
            Assert.All(entries, e =>
            {
                Assert.Equal(AppFocusMode.BuiltIn, e.FocusMode);
                Assert.False(e.NativeVoice.IsEnabled);
            });

            var antigravity = AppIntegrationPolicy.FindEntryMatching(config.Current, "Antigravity", null, null);
            Assert.NotNull(antigravity);
            Assert.Equal("Ctrl+M", antigravity!.NativeVoice.Shortcut);
            Assert.Equal(AppNativeVoiceGestureMode.Toggle, antigravity.NativeVoice.GestureMode);

            var chatgpt = AppIntegrationPolicy.FindEntryMatching(config.Current, "ChatGPT", null, null);
            var codex = AppIntegrationPolicy.FindEntryMatching(config.Current, "Codex", null, null);
            Assert.NotNull(chatgpt);
            Assert.NotNull(codex);
            Assert.Equal(chatgpt!.Id, codex!.Id);
            Assert.Equal("Ctrl+Shift+D", chatgpt.NativeVoice.Shortcut);
            Assert.Equal(AppNativeVoiceGestureMode.Toggle, chatgpt.NativeVoice.GestureMode);
            Assert.Equal("ChatGPT", chatgpt.CatalogDefinition!.Launch.ProcessNames[0]);

            var workbuddy = AppIntegrationPolicy.FindEntryMatching(config.Current, "WorkBuddy-app", null, null);
            Assert.NotNull(workbuddy);
            Assert.Equal("Ctrl+D", workbuddy!.NativeVoice.Shortcut);
            Assert.Equal(AppNativeVoiceGestureMode.Toggle, workbuddy.NativeVoice.GestureMode);
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }

    [Fact]
    public void UnifiedFocusAndNativeVoice_PersistIndependentlyAcrossReload()
    {
        string path = CreateTempConfigPath();
        try
        {
            var config = new ConfigService(path);
            var target = new CustomIntegrationInputTarget
            {
                Kind = CustomIntegrationTargetKind.WindowCoordinate,
                Coordinate = new CustomIntegrationCoordinateTarget
                {
                    HorizontalRatio = 0.5,
                    VerticalRatio = 0.88,
                    BottomInset = 44
                }
            };

            string antigravityId = AppIntegrationEntry.CatalogId("antigravity");
            config.Update(cfg =>
            {
                Assert.True(AppIntegrationPolicy.SaveRecordedCustomFocusTarget(cfg, antigravityId, target));
                AppIntegrationPolicy.SetFocusMode(cfg, antigravityId, AppFocusMode.Off);
                AppIntegrationPolicy.SetNativeVoice(cfg, antigravityId, new AppNativeVoiceConfiguration
                {
                    IsEnabled = true,
                    Shortcut = "Ctrl+M",
                    GestureMode = AppNativeVoiceGestureMode.Toggle
                });
                cfg.CustomAppIntegrations.Add(new CustomApplicationIntegration
                {
                    Id = "notes-id",
                    DisplayName = "Voice Notes",
                    ProcessName = "VoiceNotes",
                    FocusMode = AppFocusMode.Off,
                    Target = null,
                    NativeVoice = new AppNativeVoiceConfiguration
                    {
                        IsEnabled = true,
                        Shortcut = "Alt+V",
                        GestureMode = AppNativeVoiceGestureMode.Hold
                    }
                });
            });

            var reloaded = new ConfigService(path);
            var entry = AppIntegrationPolicy.FindEntryById(reloaded.Current, antigravityId);
            Assert.NotNull(entry);
            Assert.Equal(AppFocusMode.Off, entry!.FocusMode);
            Assert.NotNull(entry.CustomFocusTarget);
            Assert.True(entry.NativeVoice.IsActive);
            Assert.True(entry.NativeVoice.UsesToggleShortcut);
            Assert.Null(AppIntegrationPolicy.ResolveActiveFocusTarget(reloaded.Current, "Antigravity", null, null));
            Assert.NotNull(AppIntegrationPolicy.ResolveActiveNativeVoice(reloaded.Current, "Antigravity", null, null));

            reloaded.Update(cfg => AppIntegrationPolicy.SetFocusMode(cfg, antigravityId, AppFocusMode.BuiltIn));
            Assert.Equal("antigravity", AppIntegrationPolicy.ResolveActiveFocusTarget(reloaded.Current, "Antigravity", null, null)?.IntegrationId);
            Assert.NotNull(AppIntegrationPolicy.ResolveActiveNativeVoice(reloaded.Current, "Antigravity", null, null));

            var userEntry = AppIntegrationPolicy.FindEntryById(reloaded.Current, AppIntegrationEntry.UserId("notes-id"));
            Assert.NotNull(userEntry);
            Assert.Equal(AppFocusMode.Off, userEntry!.FocusMode);
            Assert.True(userEntry.NativeVoice.UsesHoldShortcut);
            Assert.True(userEntry.IsActive);
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }

    [Fact]
    public void LegacyConfigKeys_AreIgnoredAndCatalogDefaultsToBuiltIn()
    {
        string path = CreateTempConfigPath();
        try
        {
            File.WriteAllText(path, """
            {
              "Version": 1,
              "AppIntegrations": {
                "wechat": false,
                "antigravity": false
              },
              "CustomAppIntegrations": [
                {
                  "Id": "legacy-wechat",
                  "DisplayName": "WeChat Override",
                  "ProcessName": "WeChat",
                  "IsEnabled": true,
                  "Target": {
                    "Kind": "WindowCoordinate",
                    "Coordinate": {
                      "HorizontalRatio": 0.5,
                      "VerticalRatio": 0.9,
                      "BottomInset": 40
                    }
                  }
                },
                {
                  "Id": "legacy-slack",
                  "DisplayName": "Slack",
                  "ProcessName": "slack",
                  "IsEnabled": false,
                  "Target": {
                    "Kind": "WindowCoordinate",
                    "Coordinate": {
                      "HorizontalRatio": 0.5,
                      "VerticalRatio": 0.9,
                      "BottomInset": 40
                    }
                  }
                }
              ]
            }
            """);

            var config = new ConfigService(path);

            var wechat = AppIntegrationPolicy.FindEntryById(config.Current, AppIntegrationEntry.CatalogId("wechat"));
            Assert.NotNull(wechat);
            Assert.Equal(AppFocusMode.BuiltIn, wechat!.FocusMode);
            Assert.Null(wechat.CustomFocusTarget);

            var antigravity = AppIntegrationPolicy.FindEntryById(config.Current, AppIntegrationEntry.CatalogId("antigravity"));
            Assert.NotNull(antigravity);
            Assert.Equal(AppFocusMode.BuiltIn, antigravity!.FocusMode);

            // Duplicate catalog custom entries are dropped by sanitization; unknown legacy keys are ignored.
            Assert.Single(config.Current.CustomAppIntegrations);
            Assert.Equal("slack", config.Current.CustomAppIntegrations[0].ProcessName);
            Assert.Equal(AppFocusMode.Custom, config.Current.CustomAppIntegrations[0].FocusMode);
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }

    [Fact]
    public void UnifiedSort_PlacesNonAsciiBeforeAsciiWithoutDuplicates()
    {
        string path = CreateTempConfigPath();
        string prevLang = AppLocalization.LanguageSetting;
        try
        {
            AppLocalization.SetLanguage(AppLocalization.ChineseCode);
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                cfg.CustomAppIntegrations.Add(new CustomApplicationIntegration { Id = "lark", DisplayName = "飞书", ProcessName = "Feishu" });
                cfg.CustomAppIntegrations.Add(new CustomApplicationIntegration { Id = "slack", DisplayName = "Slack", ProcessName = "Slack" });
            });

            var sorted = AppIntegrationPolicy.GetSortedEntries(config.Current);
            Assert.Equal(AppIntegrationCatalog.All.Count + 2, sorted.Count);
            Assert.Equal(["微信 (WeChat)", "飞书"], sorted.Take(2).Select(e => e.DisplayName).OrderBy(x => x).ToArray());
            Assert.Contains(sorted, e => e.DisplayName == "Slack");
            Assert.Equal(1, sorted.Count(e => e.CatalogDefinition?.Id == "chatgpt"));
        }
        finally
        {
            AppLocalization.SetLanguage(prevLang);
            CleanupConfigPath(path);
        }
    }

    [Fact]
    public async Task MixedModeRouting_ToggleAndHoldAndFallbackWorkOrthogonally()
    {
        string path = CreateTempConfigPath();
        try
        {
            var config = new ConfigService(path);
            config.Current.InputTool = new InputToolConfig
            {
                Tool = TargetInputTool.WeChatInput,
                TriggerMode = VoiceTriggerMode.HoldToTalk,
                Shortcut = "Ctrl+F5"
            };
            config.Update(cfg =>
            {
                AppIntegrationPolicy.SetFocusMode(cfg, AppIntegrationEntry.CatalogId("antigravity"), AppFocusMode.Off);
                AppIntegrationPolicy.SetNativeVoice(cfg, AppIntegrationEntry.CatalogId("antigravity"), new AppNativeVoiceConfiguration
                {
                    IsEnabled = true,
                    Shortcut = "Ctrl+M",
                    GestureMode = AppNativeVoiceGestureMode.Toggle
                });
                cfg.CustomAppIntegrations.Add(new CustomApplicationIntegration
                {
                    Id = "hold-app",
                    DisplayName = "HoldApp",
                    ProcessName = "HoldApp",
                    FocusMode = AppFocusMode.Off,
                    NativeVoice = new AppNativeVoiceConfiguration
                    {
                        IsEnabled = true,
                        Shortcut = "Alt+H",
                        GestureMode = AppNativeVoiceGestureMode.Hold
                    }
                });
            });

            var focus = new StubFocus();
            var bt = new StubBluetooth();
            var events = new List<string>();
            using var vm = new MainViewModel(config, bt)
            {
                AppComposerFocusForTest = focus,
                SendVoiceShortcutClickForTest = s => { events.Add($"click:{s}"); return true; },
                SendVoiceShortcutDownForTest = s => { events.Add($"down:{s}"); return true; },
                SendVoiceShortcutUpForTest = s => { events.Add($"up:{s}"); return true; }
            };

            // 1. App-native Toggle with FocusMode.Off skips focus and sends click start + click stop.
            focus.ForegroundApp = new CapturedForegroundApp(100, 10, "Antigravity", null, null);
            bt.RaiseVoiceSessionStarted(1);
            await vm.PendingVoiceShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(0, focus.FocusCalls);
            bt.RaiseVoiceSessionEnded(1);
            Assert.Equal(["click:Ctrl+M", "click:Ctrl+M"], events);

            // 2. App-native Hold sends down + up.
            events.Clear();
            focus.ForegroundApp = new CapturedForegroundApp(200, 20, "HoldApp", null, null);
            bt.RaiseVoiceSessionStarted(1);
            await vm.PendingVoiceShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(2));
            bt.RaiseVoiceSessionEnded(1);
            Assert.Equal(["down:Alt+H", "up:Alt+H"], events);

            // 3. Unconfigured app falls back to global Hold shortcut.
            events.Clear();
            focus.ForegroundApp = new CapturedForegroundApp(300, 30, "Notepad", null, null);
            bt.RaiseVoiceSessionStarted(1);
            await vm.PendingVoiceShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(2));
            bt.RaiseVoiceSessionEnded(1);
            Assert.Equal(["down:Ctrl+F5", "up:Ctrl+F5"], events);
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }

    [Fact]
    public async Task MidSpeechForegroundSwitch_SkipsNativeToggleStopTapButReleasesHoldKey()
    {
        string path = CreateTempConfigPath();
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                AppIntegrationPolicy.SetFocusMode(cfg, AppIntegrationEntry.CatalogId("antigravity"), AppFocusMode.Off);
                AppIntegrationPolicy.SetNativeVoice(cfg, AppIntegrationEntry.CatalogId("antigravity"), new AppNativeVoiceConfiguration
                {
                    IsEnabled = true,
                    Shortcut = "Ctrl+M",
                    GestureMode = AppNativeVoiceGestureMode.Toggle
                });
                AppIntegrationPolicy.SetFocusMode(cfg, AppIntegrationEntry.CatalogId("workbuddy"), AppFocusMode.Off);
                AppIntegrationPolicy.SetNativeVoice(cfg, AppIntegrationEntry.CatalogId("workbuddy"), new AppNativeVoiceConfiguration
                {
                    IsEnabled = true,
                    Shortcut = "Ctrl+D",
                    GestureMode = AppNativeVoiceGestureMode.Hold
                });
            });

            var focus = new StubFocus();
            var bt = new StubBluetooth();
            var events = new List<string>();
            using var vm = new MainViewModel(config, bt)
            {
                AppComposerFocusForTest = focus,
                SendVoiceShortcutClickForTest = s => { events.Add($"click:{s}"); return true; },
                SendVoiceShortcutDownForTest = s => { events.Add($"down:{s}"); return true; },
                SendVoiceShortcutUpForTest = s => { events.Add($"up:{s}"); return true; }
            };

            // Toggle mode: switching foreground mid-speech skips stop tap.
            focus.ForegroundApp = new CapturedForegroundApp(100, 10, "Antigravity", null, null);
            focus.IsForegroundResult = true;
            bt.RaiseVoiceSessionStarted(1);
            await vm.PendingVoiceShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(2));
            focus.IsForegroundResult = false;
            bt.RaiseVoiceSessionEnded(1);
            Assert.Equal(["click:Ctrl+M"], events);

            // Hold mode: switching foreground mid-speech STILL releases the held shortcut.
            events.Clear();
            focus.ForegroundApp = new CapturedForegroundApp(200, 20, "WorkBuddy-app", null, null);
            focus.IsForegroundResult = true;
            bt.RaiseVoiceSessionStarted(1);
            await vm.PendingVoiceShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(2));
            focus.IsForegroundResult = false;
            bt.RaiseVoiceSessionEnded(1);
            Assert.Equal(["down:Ctrl+D", "up:Ctrl+D"], events);
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }

    [Fact]
    public async Task PreDispatchForegroundSwitch_CancelsNativeVoiceWithoutDispatch()
    {
        string path = CreateTempConfigPath();
        try
        {
            var config = new ConfigService(path);
            config.Update(cfg =>
            {
                AppIntegrationPolicy.SetFocusMode(cfg, AppIntegrationEntry.CatalogId("antigravity"), AppFocusMode.Off);
                AppIntegrationPolicy.SetNativeVoice(cfg, AppIntegrationEntry.CatalogId("antigravity"), new AppNativeVoiceConfiguration
                {
                    IsEnabled = true,
                    Shortcut = "Ctrl+M",
                    GestureMode = AppNativeVoiceGestureMode.Toggle
                });
            });

            var focus = new StubFocus
            {
                ForegroundApp = new CapturedForegroundApp(100, 10, "Antigravity", null, null),
                IsForegroundResult = false
            };
            var bt = new StubBluetooth();
            var events = new List<string>();
            using var vm = new MainViewModel(config, bt)
            {
                AppComposerFocusForTest = focus,
                SendVoiceShortcutClickForTest = s => { events.Add($"click:{s}"); return true; }
            };

            bt.RaiseVoiceSessionStarted(1);
            await vm.PendingVoiceShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Empty(events);
            Assert.Equal(1, bt.StopVoiceSessionCount);
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }

    [Fact]
    public void ToggleNativeVoiceWithoutShortcut_OpensPickerAndRequiresSavedShortcut()
    {
        string path = CreateTempConfigPath();
        try
        {
            var config = new ConfigService(path);
            string? nextPick = null;
            using var vm = new AppIntegrationViewModel(
                config,
                captureService: null,
                testFocusHandler: null,
                pickNativeVoiceShortcut: (_, _) => nextPick);

            var wechat = vm.Entries.First(e => e.Id == AppIntegrationEntry.CatalogId("wechat"));
            Assert.False(wechat.HasValidShortcut);

            // Cancelled picker keeps native voice OFF (no audio-only mode).
            wechat.IsNativeVoiceEnabled = true;
            Assert.False(wechat.IsNativeVoiceActive);
            Assert.Null(AppIntegrationPolicy.ResolveActiveNativeVoice(config.Current, "WeChat", null, null));

            // Confirming a valid shortcut saves and enables native voice.
            nextPick = "Ctrl+Alt+V";
            wechat.IsNativeVoiceEnabled = true;
            Assert.True(wechat.IsNativeVoiceActive);
            Assert.Equal("Ctrl+Alt+V", wechat.NativeVoiceShortcut);
            Assert.NotNull(AppIntegrationPolicy.ResolveActiveNativeVoice(config.Current, "WeChat", null, null));
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }

    [Fact]
    public async Task VoiceKeyGuard_TracksAppNativeShortcutDuringSessionAndRestoresGlobalOnEndOrReset()
    {
        string path = CreateTempConfigPath();
        try
        {
            var config = new ConfigService(path);
            config.Current.InputTool = new InputToolConfig
            {
                Tool = TargetInputTool.Custom,
                TriggerMode = VoiceTriggerMode.HoldToTalk,
                Shortcut = "F5"
            };
            config.Update(cfg =>
            {
                AppIntegrationPolicy.SetFocusMode(cfg, AppIntegrationEntry.CatalogId("antigravity"), AppFocusMode.Off);
                AppIntegrationPolicy.SetNativeVoice(cfg, AppIntegrationEntry.CatalogId("antigravity"), new AppNativeVoiceConfiguration
                {
                    IsEnabled = true,
                    Shortcut = "Ctrl+M",
                    GestureMode = AppNativeVoiceGestureMode.Toggle
                });
            });

            var focus = new StubFocus
            {
                ForegroundApp = new CapturedForegroundApp(100, 10, "Antigravity", null, null)
            };
            var bt = new StubBluetooth();
            using var vm = new MainViewModel(config, bt)
            {
                AppComposerFocusForTest = focus,
                SendVoiceShortcutClickForTest = _ => true,
                SendVoiceShortcutDownForTest = _ => true,
                SendVoiceShortcutUpForTest = _ => true
            };

            // Global bare F5 + enabled non-F5 app-native voice keeps idle suppression active for pre-voice hold.
            Assert.True(vm.IsVoiceKeyGuardSuppressionEnabledForTest);

            // App-native Ctrl+M keeps suppression enabled during the session and while enabled after end.
            bt.RaiseVoiceSessionStarted(1);
            await vm.PendingVoiceShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.True(vm.IsVoiceKeyGuardSuppressionEnabledForTest);
            bt.RaiseVoiceSessionEnded(1);
            Assert.True(vm.IsVoiceKeyGuardSuppressionEnabledForTest);

            // When foreground falls back to global bare F5, suppression yields for that session,
            // then restores true while a non-F5 native voice app remains enabled.
            focus.ForegroundApp = new CapturedForegroundApp(200, 20, "Notepad", null, null);
            bt.RaiseVoiceSessionStarted(1);
            await vm.PendingVoiceShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(vm.IsVoiceKeyGuardSuppressionEnabledForTest);
            vm.ResetVoiceState();
            Assert.True(vm.IsVoiceKeyGuardSuppressionEnabledForTest);

            // Disabling the non-F5 native voice integration allows idle suppression to turn off.
            config.Update(cfg => AppIntegrationPolicy.SetNativeVoice(cfg, AppIntegrationEntry.CatalogId("antigravity"), new AppNativeVoiceConfiguration
            {
                IsEnabled = false,
                Shortcut = "Ctrl+M",
                GestureMode = AppNativeVoiceGestureMode.Toggle
            }));
            vm.UpdateVoiceKeyGuard();
            Assert.False(vm.IsVoiceKeyGuardSuppressionEnabledForTest);

            // Conversely, global Ctrl+F5 + app-native bare F5 yields suppression during the session and restores true on end.
            focus.ForegroundApp = new CapturedForegroundApp(100, 10, "Antigravity", null, null);
            config.Current.InputTool.Shortcut = "Ctrl+F5";
            vm.UpdateVoiceKeyGuard();
            Assert.True(vm.IsVoiceKeyGuardSuppressionEnabledForTest);

            config.Update(cfg =>
            {
                AppIntegrationPolicy.SetNativeVoice(cfg, AppIntegrationEntry.CatalogId("antigravity"), new AppNativeVoiceConfiguration
                {
                    IsEnabled = true,
                    Shortcut = "F5",
                    GestureMode = AppNativeVoiceGestureMode.Toggle
                });
            });
            bt.RaiseVoiceSessionStarted(1);
            await vm.PendingVoiceShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.False(vm.IsVoiceKeyGuardSuppressionEnabledForTest);
            bt.RaiseVoiceSessionEnded(1);
            Assert.True(vm.IsVoiceKeyGuardSuppressionEnabledForTest);
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }

    [Fact]
    public void Dispose_UnsubscribesAppIntegrationSettingsChangedHandler()
    {
        string path = CreateTempConfigPath();
        try
        {
            var config = new ConfigService(path);
            config.Current.InputTool.Shortcut = "F5";
            var vm = new MainViewModel(config, new StubBluetooth());
            var appIntegrationVm = vm.AppIntegrationVm;
            Assert.False(vm.IsVoiceKeyGuardSuppressionEnabledForTest);

            vm.Dispose();

            // Mutate global shortcut to non-F5 and trigger AppIntegrationVm.SettingsChanged.
            // If Dispose leaked the handler, UpdateVoiceKeyGuard would flip suppression to true.
            config.Current.InputTool.Shortcut = "Ctrl+F5";
            appIntegrationVm.DisableAll();
            Assert.False(vm.IsVoiceKeyGuardSuppressionEnabledForTest);
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }

    [Fact]
    public void ResolveExplicitFocusTarget_RespectsCatalogFocusModeAndPreservesUserCustomTarget()
    {
        var savedTarget = new CustomIntegrationInputTarget
        {
            Kind = CustomIntegrationTargetKind.WindowCoordinate,
            Coordinate = new CustomIntegrationCoordinateTarget
            {
                HorizontalRatio = 0.5,
                VerticalRatio = 0.9,
                BottomInset = 40
            }
        };

        var config = new AppConfig();
        string wechatId = AppIntegrationEntry.CatalogId("wechat");
        var wechatFg = new CapturedForegroundApp(100, 10, "WeChat", null, null);

        // Catalog app with saved custom target + FocusMode.Custom -> uses custom target.
        Assert.True(AppIntegrationPolicy.SaveRecordedCustomFocusTarget(config, wechatId, savedTarget));
        var customResult = AppComposerFocus.ResolveExplicitFocusTarget(wechatFg, config);
        Assert.Equal(wechatId, customResult.IntegrationId);
        Assert.NotNull(customResult.CustomTarget);

        // Catalog app switched back to BuiltIn -> ignores preserved custom target, uses built-in.
        AppIntegrationPolicy.SetFocusMode(config, wechatId, AppFocusMode.BuiltIn);
        var builtInResult = AppComposerFocus.ResolveExplicitFocusTarget(wechatFg, config);
        Assert.Equal("wechat", builtInResult.IntegrationId);
        Assert.Null(builtInResult.CustomTarget);

        // Catalog app switched to Off -> falls through to built-in rather than inactive custom target.
        AppIntegrationPolicy.SetFocusMode(config, wechatId, AppFocusMode.Off);
        var offResult = AppComposerFocus.ResolveExplicitFocusTarget(wechatFg, config);
        Assert.Equal("wechat", offResult.IntegrationId);
        Assert.Null(offResult.CustomTarget);

        // User-added app with saved custom target + FocusMode.Off -> still uses saved target for explicit FocusInput.
        config.CustomAppIntegrations.Add(new CustomApplicationIntegration
        {
            Id = "slack-id",
            DisplayName = "Slack",
            ProcessName = "Slack",
            FocusMode = AppFocusMode.Off,
            Target = savedTarget.Clone()
        });
        var slackFg = new CapturedForegroundApp(200, 20, "Slack", null, null);
        var userResult = AppComposerFocus.ResolveExplicitFocusTarget(slackFg, config);
        Assert.Equal(AppIntegrationEntry.UserId("slack-id"), userResult.IntegrationId);
        Assert.NotNull(userResult.CustomTarget);
    }

    [Fact]
    public void ChatGptCodexCustomFocusTarget_IsScopedToRecordedProcess()
    {
        var config = new AppConfig();
        string chatgptId = AppIntegrationEntry.CatalogId("chatgpt");

        var codexTarget = new CustomIntegrationInputTarget
        {
            Kind = CustomIntegrationTargetKind.WindowCoordinate,
            TargetProcessName = "Codex.exe",
            Coordinate = new CustomIntegrationCoordinateTarget
            {
                HorizontalRatio = 0.63,
                VerticalRatio = 0.9,
                BottomInset = 40
            }
        };

        Assert.True(AppIntegrationPolicy.SaveRecordedCustomFocusTarget(config, chatgptId, codexTarget));

        // Codex gets the recorded custom target (with normalized TargetProcessName).
        var codexResolved = AppIntegrationPolicy.ResolveActiveFocusTarget(config, "Codex", null, null);
        Assert.NotNull(codexResolved);
        Assert.True(codexResolved!.IsCustom);
        Assert.Equal("Codex", codexResolved.CustomTarget?.TargetProcessName);
        Assert.Equal(0.63, codexResolved.CustomTarget?.Coordinate?.HorizontalRatio);

        // ChatGPT must NOT reuse Codex's coordinates; it falls back to built-in focus.
        var chatgptResolved = AppIntegrationPolicy.ResolveActiveFocusTarget(config, "ChatGPT", null, null);
        Assert.NotNull(chatgptResolved);
        Assert.False(chatgptResolved!.IsCustom);
        Assert.Equal("chatgpt", chatgptResolved.IntegrationId);
        Assert.Null(chatgptResolved.CustomTarget);

        // Explicit FocusInput enforces the same process scoping.
        var codexExplicit = AppComposerFocus.ResolveExplicitFocusTarget(new CapturedForegroundApp(101, 11, "Codex", null, null), config);
        Assert.NotNull(codexExplicit.CustomTarget);
        var chatgptExplicit = AppComposerFocus.ResolveExplicitFocusTarget(new CapturedForegroundApp(102, 12, "ChatGPT", null, null), config);
        Assert.Null(chatgptExplicit.CustomTarget);
        Assert.Equal("chatgpt", chatgptExplicit.IntegrationId);

        // Reverse direction: ChatGPT-recorded target applies only to ChatGPT, not Codex.
        var chatgptTarget = codexTarget.Clone();
        chatgptTarget.TargetProcessName = "ChatGPT";
        chatgptTarget.Coordinate!.HorizontalRatio = 0.42;
        Assert.True(AppIntegrationPolicy.SaveRecordedCustomFocusTarget(config, chatgptId, chatgptTarget));
        Assert.True(AppIntegrationPolicy.ResolveActiveFocusTarget(config, "ChatGPT", null, null)!.IsCustom);
        Assert.False(AppIntegrationPolicy.ResolveActiveFocusTarget(config, "Codex", null, null)!.IsCustom);

        // Legacy target without TargetProcessName remains compatible with both processes.
        var unscopedTarget = codexTarget.Clone();
        unscopedTarget.TargetProcessName = null;
        Assert.True(AppIntegrationPolicy.SaveRecordedCustomFocusTarget(config, chatgptId, unscopedTarget));
        Assert.True(AppIntegrationPolicy.ResolveActiveFocusTarget(config, "ChatGPT", null, null)!.IsCustom);
        Assert.True(AppIntegrationPolicy.ResolveActiveFocusTarget(config, "Codex", null, null)!.IsCustom);
    }

    [Theory]
    [InlineData("Ctrl+bad-key")]
    [InlineData(null)]
    [InlineData("")]
    public void InvalidOrMissingNativeVoiceShortcut_DisablesEntryWithoutActivatingDefault(string? shortcut)
    {
        string path = CreateTempConfigPath();
        try
        {
            string shortcutJson = shortcut == null ? "null" : $"\"{shortcut}\"";
            File.WriteAllText(path, $$"""
            {
              "Version": 1,
              "CatalogAppIntegrations": {
                "antigravity": {
                  "FocusMode": "BuiltIn",
                  "NativeVoice": {
                    "IsEnabled": true,
                    "Shortcut": {{shortcutJson}},
                    "GestureMode": "Toggle"
                  }
                }
              },
              "CustomAppIntegrations": [
                {
                  "Id": "custom-notes",
                  "DisplayName": "Notes",
                  "ProcessName": "Notes",
                  "FocusMode": "Off",
                  "NativeVoice": {
                    "IsEnabled": true,
                    "Shortcut": {{shortcutJson}},
                    "GestureMode": "Toggle"
                  }
                }
              ]
            }
            """);

            var config = new ConfigService(path);

            // Catalog app stays disabled while still exposing its preset shortcut for UI display.
            var antigravity = AppIntegrationPolicy.FindEntryById(config.Current, AppIntegrationEntry.CatalogId("antigravity"));
            Assert.NotNull(antigravity);
            Assert.False(antigravity!.NativeVoice.IsEnabled);
            Assert.False(antigravity.NativeVoice.IsActive);
            Assert.Equal("Ctrl+M", antigravity.NativeVoice.Shortcut);
            Assert.Null(AppIntegrationPolicy.ResolveActiveNativeVoice(config.Current, "Antigravity", null, null));

            // User-added app stays disabled with a null persisted shortcut.
            var notes = AppIntegrationPolicy.FindEntryById(config.Current, AppIntegrationEntry.UserId("custom-notes"));
            Assert.NotNull(notes);
            Assert.False(notes!.NativeVoice.IsEnabled);
            Assert.False(notes.NativeVoice.IsActive);
            Assert.Null(notes.NativeVoice.Shortcut);
            Assert.Null(AppIntegrationPolicy.ResolveActiveNativeVoice(config.Current, "Notes", null, null));
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }

    [Fact]
    public async Task GlobalVoice_CancelsAndReportsError_WhenForegroundChangesDuringPendingVoiceEndWait()
    {
        string path = CreateTempConfigPath();
        try
        {
            var config = new ConfigService(path);
            config.Current.InputTool = new InputToolConfig
            {
                Tool = TargetInputTool.Custom,
                TriggerMode = VoiceTriggerMode.HoldToTalk,
                Shortcut = "Ctrl+Alt+V"
            };

            var focus = new StubFocus
            {
                ForegroundApp = new CapturedForegroundApp(300, 30, "Notepad", null, null),
                IsForegroundResult = true
            };
            var bt = new StubBluetooth();
            var sentDowns = new List<string>();
            using var vm = new MainViewModel(config, bt)
            {
                AppComposerFocusForTest = focus,
                SendVoiceShortcutDownForTest = s => { sentDowns.Add(s); return true; },
                SendVoiceShortcutUpForTest = _ => true
            };

            var pendingEnd = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            typeof(MainViewModel).GetField("_pendingVoiceEndTask", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(vm, pendingEnd.Task);

            bt.RaiseVoiceSessionStarted(1);
            focus.IsForegroundResult = false;
            pendingEnd.SetResult();
            await vm.PendingVoiceShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Empty(sentDowns);
            Assert.Equal(0, bt.AudioReleaseCount);
            Assert.Equal(1, bt.StopVoiceSessionCount);
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }

    [Fact]
    public async Task GlobalUsbIpVoice_CancelsAndReportsError_WhenForegroundChangesDuringUsbIpWait()
    {
        string path = CreateTempConfigPath();
        try
        {
            var config = new ConfigService(path);
            config.Current.InputTool = new InputToolConfig
            {
                Tool = TargetInputTool.DoubaoInput,
                TriggerMode = VoiceTriggerMode.HoldToTalk,
                Shortcut = "Ctrl+Alt+O"
            };

            var focus = new StubFocus
            {
                ForegroundApp = new CapturedForegroundApp(301, 31, "Notepad", null, null),
                IsForegroundResult = true
            };
            var bt = new StubBluetooth();
            using var usb = new StubUsbKeyboardSender();
            using var vm = new MainViewModel(
                config,
                bt,
                executeMapping: null,
                loadUsbKeyboard: () => usb,
                isAdministrator: () => true,
                activateUsbKeyboard: _ =>
                {
                    focus.IsForegroundResult = false;
                    return true;
                })
            {
                AppComposerFocusForTest = focus
            };

            bt.RaiseVoiceSessionStarted(1);
            await vm.PendingVoiceShortcutTaskForTest.WaitAsync(TimeSpan.FromSeconds(2));

            Assert.Empty(usb.DownCalls);
            Assert.Empty(usb.ClickCalls);
            Assert.Equal(0, bt.AudioReleaseCount);
            Assert.Equal(1, bt.StopVoiceSessionCount);
        }
        finally
        {
            CleanupConfigPath(path);
        }
    }
}
