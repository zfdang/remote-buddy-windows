// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Integrations;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.InputTools.Tools;

public sealed class WisprFlowInputTool : VoiceInputToolDefinition
{
    public override TargetInputTool Tool => TargetInputTool.WisprFlow;
    public override string DisplayNameKey => "Integrations_WisprFlow_Title";
    public override string CardDescriptionKey => "Integrations_WisprFlow_Setup";
    public override string CardSummaryKey => "Integrations_WisprFlow_Summary";
    public override string DefaultShortcut => "Ctrl+Win";
    public override VoiceTriggerMode DefaultTriggerMode => VoiceTriggerMode.HoldToTalk;
    public override AppLaunchTarget ApplicationLaunchTarget { get; } = new(
        ProcessNames: ["Wispr Flow", "WisprFlow"],
        ExecutableNames: ["Wispr Flow.exe", "WisprFlow.exe"],
        CandidatePaths:
        [
            @"%LocalAppData%\WisprFlow\Wispr Flow.exe",
            @"%LocalAppData%\WisprFlow\WisprFlow.exe",
            @"%LocalAppData%\Programs\Wispr Flow\Wispr Flow.exe",
            @"%ProgramFiles%\Wispr Flow\Wispr Flow.exe",
            @"%ProgramFiles(x86)%\Wispr Flow\Wispr Flow.exe"
        ],
        StartMenuKeywords: ["Wispr Flow", "WisprFlow"]);

    public override VoiceInputToolSetupSteps BuildSetupSteps(VoiceTriggerMode triggerMode) => new(
        AppLocalization.Get("Onboarding_Setup_Wispr_1"),
        AppLocalization.Get("Onboarding_Setup_Wispr_2"),
        AppLocalization.Get("Onboarding_Setup_Wispr_3"),
        AppLocalization.Get("Onboarding_Setup_Wispr_4Prefix") + WizardMicrophoneSetup);
}
