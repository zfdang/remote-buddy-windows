// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Integrations;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.InputTools.Tools;

public sealed class TypelessInputTool : VoiceInputToolDefinition
{
    public override TargetInputTool Tool => TargetInputTool.Typeless;
    public override string DisplayNameKey => "Integrations_Typeless_Title";
    public override string CardDescriptionKey => "Integrations_Typeless_Setup";
    public override string CardSummaryKey => "Integrations_Typeless_Summary";
    public override string DefaultShortcut => "Ctrl+Alt+V";
    public override VoiceTriggerMode DefaultTriggerMode => VoiceTriggerMode.ClickToToggle;
    public override IReadOnlyList<VoiceTriggerMode> SupportedTriggerModes => [VoiceTriggerMode.ClickToToggle];
    public override AppLaunchTarget ApplicationLaunchTarget { get; } = new(
        ProcessNames: ["Typeless"],
        ExecutableNames: ["Typeless.exe"],
        CandidatePaths:
        [
            @"%LocalAppData%\Programs\Typeless\Typeless.exe",
            @"%LocalAppData%\Typeless\Typeless.exe",
            @"%ProgramFiles%\Typeless\Typeless.exe"
        ],
        StartMenuKeywords: ["Typeless"]);
    // Command and own-window modes act without inserting text into the focused window.
    public override bool AllowExternalTranscriptionConfirmation => true;
    public override string ExternalTranscriptionConfirmationLabelKey => "Onboarding_Step7_ExternalConfirm_Typeless";

    public override VoiceInputToolSetupSteps BuildSetupSteps(VoiceTriggerMode triggerMode) => new(
        AppLocalization.Get("Onboarding_Setup_Typeless_1"),
        AppLocalization.Get("Onboarding_Setup_Typeless_2"),
        AppLocalization.Get("Onboarding_Setup_Typeless_3"),
        AppLocalization.Get("Onboarding_Setup_Typeless_4Prefix") + WizardMicrophoneSetup);
}
