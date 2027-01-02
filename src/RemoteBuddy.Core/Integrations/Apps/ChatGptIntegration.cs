// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Integrations.Apps;

public sealed class ChatGptIntegration : AppIntegrationDefinition
{
    public override string Id => "chatgpt";
    public override PresetApplication PresetApplication => PresetApplication.ChatGPT;
    public override string? LiteralDisplayName => "ChatGPT";
    public override string DetailKey => "AppIntegration_ChatGPT_Detail";

    // Match both ChatGPT and Codex in the foreground while completing all ChatGPT launch
    // probes before falling back to Codex.
    public override AppLaunchSpec Launch { get; } = new(
        ProcessNames: ["ChatGPT", "Codex"],
        ExecutableNames: ["ChatGPT.exe", "Codex.exe"],
        CandidatePaths:
        [
            @"%LocalAppData%\Programs\ChatGPT\ChatGPT.exe",
            @"%ProgramFiles%\OpenAI\ChatGPT\ChatGPT.exe",
            @"%LocalAppData%\Programs\Codex\Codex.exe",
            @"%ProgramFiles%\OpenAI\Codex\Codex.exe"
        ],
        LaunchPriorityTargets:
        [
            new AppLaunchTarget(
                ProcessNames: ["ChatGPT"],
                ExecutableNames: ["ChatGPT.exe"],
                CandidatePaths:
                [
                    @"%LocalAppData%\Programs\ChatGPT\ChatGPT.exe",
                    @"%ProgramFiles%\OpenAI\ChatGPT\ChatGPT.exe"
                ],
                StartMenuKeywords: ["ChatGPT"]),
            new AppLaunchTarget(
                ProcessNames: ["Codex"],
                ExecutableNames: ["Codex.exe"],
                CandidatePaths:
                [
                    @"%LocalAppData%\Programs\Codex\Codex.exe",
                    @"%ProgramFiles%\OpenAI\Codex\Codex.exe"
                ],
                StartMenuKeywords: ["Codex"])
        ]);

    public override ComposerFocusProfile Focus { get; } = new()
    {
        AutomationIds = ["prompttextarea"],
        ExactLabels =
        [
            "askanything",
            "askchatgpt",
            "askafollowup",
            "askcodexanything",
            "workwithcodex",
            "workwithchatgpt",
            "doanything",
            "messagechatgpt",
            "typeanything",
            "询问任何问题",
            "询问chatgpt",
            "与codex协作",
            "与chatgpt协作",
            "提出后续问题",
            "詢問任何問題",
            "詢問chatgpt",
            "輸入訊息",
            "傳送訊息",
            "與codex協作",
            "與chatgpt協作",
            "提出後續問題",
            "随心输入",
            "随便问点什么",
            "输入任何内容",
            "给chatgpt发送消息",
            "向chatgpt提问"
        ],
        LabelPrefixes = ["askanything", "随心输入", "询问任何问题"],
        AdjacentButtonMode = ComposerAdjacentButtonMode.VoiceAndSendButtons,
        AllowLowerHalfWideFallback = true,
        FallbackControlKinds = [ComposerControlKind.Edit]
    };

    public override AppNativeVoicePreset? DefaultNativeVoice { get; } =
        new("Ctrl+Shift+D", AppNativeVoiceGestureMode.Toggle);
}
