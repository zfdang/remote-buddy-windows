// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Windows.Threading;
using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Bluetooth;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.InputTools;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.ViewModels;

public partial class MainViewModel
{
    private int? _pendingVoiceModeIndex;
    private int _pendingUsbVoiceEnds;
    private DispatcherTimer? _pendingVoiceModeTimer;
    private bool _startupVoiceToolPrepared;

    internal VoiceToolLauncher VoiceToolLauncher { get; } = new();

    internal string VoiceModeDiagnostic
    {
        get
        {
            var config = _configService.Current;
            var active = config.VoiceInputModes.Active;
            var tool = config.InputTool.Tool;
            string index = active != null
                ? config.VoiceInputModes.ActiveIndex.ToString(CultureInfo.InvariantCulture)
                : "none";
            string app = VoiceInputToolCatalog.Get(tool).ApplicationLaunchTarget?.ExecutableNames.FirstOrDefault() ?? "none";
            return $"mode_index={index} tool={tool} app={app}";
        }
    }

    internal void PrepareStartupVoiceToolIfNeeded()
    {
        if (_disposed || _startupVoiceToolPrepared || ActiveOnboardingVm != null ||
            _configService.Current.NeedsInitialOnboarding ||
            _configService.Current.VoiceInputModes.Active == null)
        {
            return;
        }

        _startupVoiceToolPrepared = true;
        PrepareSelectedVoiceTool("startup");
    }

    internal void PrepareSelectedVoiceTool(string reason, bool showSwitchedStatusOnAvailable = false)
    {
        if (_disposed || ActiveOnboardingVm != null) return;
        var active = _configService.Current.VoiceInputModes.Active?.Clone();
        if (active == null) return;

        VoiceToolLauncher.Prepare(active.Tool, reason, outcome =>
        {
            if (_disposed || ActiveOnboardingVm != null) return;
            var currentActive = _configService.Current.VoiceInputModes.Active;
            if (!Equals(currentActive, active)) return;

            switch (outcome)
            {
                case VoiceToolLaunchOutcome.Available:
                    if (showSwitchedStatusOnAvailable)
                    {
                        ActionFeedbackCenter.RecordStatus(
                            nameof(ButtonAction.CycleVoiceInputMode),
                            AppLocalization.Format("VoiceMode_Switched", active.DisplayName),
                            null);
                    }
                    break;
                case VoiceToolLaunchOutcome.Missing:
                {
                    string toolName = VoiceInputToolCatalog.Get(active.Tool).GetDisplayName();
                    ActionFeedbackCenter.RecordFailure(
                        "voice_tool_launch",
                        AppLocalization.Format("VoiceMode_Launch", toolName),
                        AppLocalization.Format("VoiceMode_NotFound", toolName));
                    break;
                }
                case VoiceToolLaunchOutcome.Failed:
                {
                    string toolName = VoiceInputToolCatalog.Get(active.Tool).GetDisplayName();
                    ActionFeedbackCenter.RecordFailure(
                        "voice_tool_launch",
                        AppLocalization.Format("VoiceMode_Launch", toolName),
                        AppLocalization.Get("VoiceMode_LaunchFailed"));
                    break;
                }
            }
        });
    }

    internal bool IsVoiceConfigurationBusy
    {
        get
        {
            if (ActiveOnboardingVm != null) return true;
            lock (_voiceLifecycleLock)
            {
                return IsVoiceSessionBusyLocked();
            }
        }
    }

    internal (VoiceInputModes Modes, bool CanSwitch) GetTrayVoiceModeMenuSnapshot() =>
        (_configService.Current.VoiceInputModes.Clone(),
         !_configService.Current.NeedsInitialOnboarding && !IsVoiceConfigurationBusy);

    // A mode change can unload the USB keyboard needed by the previous stop tap.
    private bool IsVoiceSessionBusyLocked() =>
        _pendingUsbVoiceEnds != 0 ||
        _liveVoiceToken != 0 ||
        _activeVoiceSession != null ||
        _bluetoothManager.IsStreaming ||
        _bluetoothManager.SessionState != BluetoothSessionState.Idle;

    private void CycleVoiceInputMode()
    {
        var modes = _configService.Current.VoiceInputModes;
        if (modes.Entries.Count <= 1)
        {
            ActionFeedbackCenter.RecordFailure(
                nameof(ButtonAction.CycleVoiceInputMode),
                ButtonActionCatalog.GetDisplayName(ButtonAction.CycleVoiceInputMode),
                AppLocalization.Get("VoiceMode_NeedMore"));
            return;
        }

        int current;
        lock (_voiceLifecycleLock)
        {
            current = _pendingVoiceModeIndex ?? modes.ActiveIndex;
        }
        int nextIndex = (current + 1) % modes.Entries.Count;
        SwitchVoiceInputMode(nextIndex);
    }

    public bool SwitchVoiceInputMode(int index)
    {
        if (ActiveOnboardingVm != null) return false;

        var modes = _configService.Current.VoiceInputModes;
        if (index < 0 || index >= modes.Entries.Count) return false;

        if (index == modes.ActiveIndex)
        {
            CancelPendingVoiceModeChange();
            AppLogger.Info($"VOICE MODE already_active {VoiceModeDiagnostic}", "MainViewModel");
            ActionFeedbackCenter.RecordStatus(
                nameof(ButtonAction.CycleVoiceInputMode),
                AppLocalization.Format("VoiceMode_AlreadyActive", modes.Entries[index].DisplayName),
                null);
            return false;
        }

        lock (_voiceLifecycleLock)
        {
            _pendingVoiceModeIndex = index;
        }

        ApplyPendingVoiceInputModeChange();
        bool stillPending;
        lock (_voiceLifecycleLock)
        {
            stillPending = _pendingVoiceModeIndex != null;
        }
        if (stillPending && System.Windows.Application.Current?.Dispatcher is { } dispatcher)
        {
            if (_pendingVoiceModeTimer == null)
            {
                _pendingVoiceModeTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(100)
                };
                _pendingVoiceModeTimer.Tick += (_, _) => ApplyPendingVoiceInputModeChange();
            }
            _pendingVoiceModeTimer.Start();
        }
        return true;
    }

    private void ApplyPendingVoiceInputModeChange()
    {
        if (ActiveOnboardingVm != null) return;

        int targetIndex;
        lock (_voiceLifecycleLock)
        {
            if (_pendingVoiceModeIndex is not { } pending) return;
            if (IsVoiceSessionBusyLocked()) return;

            _pendingVoiceModeIndex = null;
            targetIndex = pending;
        }

        _pendingVoiceModeTimer?.Stop();

        var previousTool = _configService.Current.InputTool.Tool;
        if (_configService.TrySelectVoiceInputMode(targetIndex, out var activeMode) && activeMode != null)
        {
            AppLogger.Info($"VOICE MODE switched from={previousTool} {VoiceModeDiagnostic}", "MainViewModel");
            IntegrationsVm.Reload();
            GeneralVm.RefreshState();
            PrepareSelectedVoiceTool("mode_switch", showSwitchedStatusOnAvailable: true);
        }
    }

    internal void CancelPendingVoiceModeChange()
    {
        lock (_voiceLifecycleLock)
        {
            _pendingVoiceModeIndex = null;
        }
        _pendingVoiceModeTimer?.Stop();
    }

    public bool DeleteVoiceInputMode(int index)
    {
        if (IsVoiceConfigurationBusy) return false;
        CancelPendingVoiceModeChange();
        if (!_configService.TryRemoveVoiceInputMode(index, out bool removedActive, out var activeMode))
        {
            return false;
        }

        IntegrationsVm.Reload();
        GeneralVm.RefreshState();
        if (removedActive)
        {
            AppLogger.Info($"VOICE MODE removed_active {VoiceModeDiagnostic}", "MainViewModel");
            if (activeMode != null)
            {
                PrepareSelectedVoiceTool("mode_removal");
            }
        }
        return true;
    }

    public bool RenameVoiceInputMode(int index, string? rawName)
    {
        if (IsVoiceConfigurationBusy) return false;
        if (!_configService.TryUpdateVoiceInputModeName(index, rawName))
        {
            return false;
        }

        IntegrationsVm.Reload();
        GeneralVm.RefreshState();
        return true;
    }
}
