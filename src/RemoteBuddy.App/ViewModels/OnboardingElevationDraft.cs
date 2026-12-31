// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Text.Json;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.ViewModels;

internal sealed record OnboardingElevationDraft(WizardMode Mode, WizardStep Step, TargetInputTool Tool,
    VoiceTriggerMode TriggerMode, string Shortcut, RemoteDevice? Device,
    int? VoiceModeIndex = null, string? VoiceModeName = null)
{
    internal bool TrySave(string configPath, Guid id)
    {
        try
        {
            using var stream = new FileStream(GetPath(configPath, id), FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(stream, this);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            AppLogger.Warn($"Could not save onboarding progress for elevation: {error.GetType().Name}", nameof(OnboardingElevationDraft));
            Delete(configPath, id);
            return false;
        }
    }

    internal static OnboardingElevationDraft? Consume(string configPath, Guid id)
    {
        try
        {
            using var stream = File.OpenRead(GetPath(configPath, id));
            var draft = JsonSerializer.Deserialize<OnboardingElevationDraft>(stream);
            if (draft == null) return null;
            if (draft.VoiceModeIndex is < 0 or >= VoiceInputModes.Limit) return null;
            if (draft.Mode != WizardMode.DeviceOnly &&
                (!Enum.IsDefined(draft.Tool) || !Enum.IsDefined(draft.TriggerMode)))
                return null;
            bool validDriverCheckStep = draft is { Mode: WizardMode.Full, Step: WizardStep.DriverCheck };
            bool validDeviceConnectStep = draft is { Mode: WizardMode.Full or WizardMode.DeviceOnly, Step: WizardStep.DeviceConnect };
            bool validUsbIpStep = draft is { Mode: WizardMode.Full or WizardMode.Integration, Step: WizardStep.ImeConfig or WizardStep.TranscriptionVerify } &&
                InputToolConfig.UsesUsbIp(draft.Tool) && Enum.IsDefined(draft.TriggerMode) &&
                NativeInputSender.TryParseShortcut(draft.Shortcut, out _, out _);
            bool validButtonTestStep = draft is { Mode: WizardMode.Full or WizardMode.DeviceOnly, Step: WizardStep.ButtonTest } &&
                draft.Device is { BluetoothAddress: not 0 };
            return validDriverCheckStep || validDeviceConnectStep || validUsbIpStep || validButtonTestStep
                ? draft
                : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            AppLogger.Warn($"Could not restore onboarding progress after elevation: {error.GetType().Name}", nameof(OnboardingElevationDraft));
            return null;
        }
        finally
        {
            Delete(configPath, id);
        }
    }

    internal static void Delete(string configPath, Guid id)
    {
        try { File.Delete(GetPath(configPath, id)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string GetPath(string configPath, Guid id) => configPath + $".onboarding-{id:N}.json";
}
