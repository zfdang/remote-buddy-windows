// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.Services;
using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Integrations;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public class AppIntegrationCatalogTests
{
    [Fact]
    public void Catalog_RegistersExpectedIntegrationsWithUniqueMetadata()
    {
        string[] expectedIds = ["wechat", "antigravity", "chatgpt", "claude", "deepseek", "workbuddy"];
        Assert.Equal(expectedIds, AppIntegrationCatalog.All.Select(d => d.Id).ToArray());

        var uniquePresets = AppIntegrationCatalog.All.Select(d => d.PresetApplication).ToHashSet();
        Assert.Equal(AppIntegrationCatalog.All.Count, uniquePresets.Count);

        var processNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var definition in AppIntegrationCatalog.All)
        {
            Assert.True(AppIntegrationCatalog.TryGetById(definition.Id, out var byId));
            Assert.Same(definition, byId);

            Assert.True(AppIntegrationCatalog.TryGetByPresetApplication(definition.PresetApplication, out var byPreset));
            Assert.Same(definition, byPreset);

            Assert.NotEmpty(definition.Launch.ProcessNames);
            Assert.NotEmpty(definition.Launch.ExecutableNames);
            Assert.NotEmpty(definition.Launch.CandidatePaths);

            foreach (string processName in definition.Launch.ProcessNames)
            {
                Assert.True(processNames.Add(processName), $"Duplicate process name '{processName}'.");
                Assert.True(AppIntegrationCatalog.TryGetByProcessName(processName, out var byProc));
                Assert.Same(definition, byProc);
            }
        }
    }

    [Fact]
    public void Catalog_ProvidesNonEmptyLocalizedNamesAndDetails_InBothLanguages()
    {
        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            foreach (string lang in new[] { AppLocalization.ChineseCode, AppLocalization.EnglishCode })
            {
                AppLocalization.SetLanguage(lang);
                foreach (var definition in AppIntegrationCatalog.All)
                {
                    Assert.False(string.IsNullOrWhiteSpace(definition.GetDisplayName()));
                    Assert.False(string.IsNullOrWhiteSpace(definition.GetDetail()));
                }
            }
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public void Catalog_StaysInSyncWithLauncherAndViewModel()
    {
        foreach (var definition in AppIntegrationCatalog.All)
        {
            var launcherNames = WindowsApplicationLauncher.GetPresetProcessNames(definition.PresetApplication);
            Assert.Equal(definition.Launch.ProcessNames, launcherNames);
        }

        string path = Path.Combine(Path.GetTempPath(), $"vib-app-catalog-{Guid.NewGuid():N}.json");
        try
        {
            var config = new ConfigService(path);
            var vm = new AppIntegrationViewModel(config);
            Assert.Equal(
                AppIntegrationCatalog.All.Select(d => AppIntegrationEntry.CatalogId(d.Id)).OrderBy(x => x).ToArray(),
                vm.Entries.Select(a => a.Id).OrderBy(x => x).ToArray());
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        }
    }

    [Fact]
    public void Catalog_ScoresComposersAndButtonsPerDescriptor()
    {
        Assert.Equal(2, AppIntegrationCatalog.ScoreComposer("chatgpt", "prompt-textarea", ""));
        Assert.True(AppIntegrationCatalog.ScoreComposer("chatgpt", "", "Work with Codex") > 0);
        Assert.True(AppIntegrationCatalog.ScoreComposer("chatgpt", "", "Work with ChatGPT") > 0);
        Assert.True(AppIntegrationCatalog.ScoreComposer("chatgpt", "", "Do anything") > 0);
        Assert.Equal(2, AppIntegrationCatalog.ScoreComposer("chatgpt", "prompt-textarea", ""));
        foreach (string label in new[]
                 {
                     "Ask ChatGPT",
                     "Ask a follow-up",
                     "询问 ChatGPT",
                     "与 Codex 协作",
                     "与 ChatGPT 协作",
                     "提出后续问题",
                     "詢問任何問題",
                     "詢問 ChatGPT",
                     "輸入訊息",
                     "傳送訊息",
                     "與 Codex 協作",
                     "與 ChatGPT 協作",
                     "提出後續問題"
                 })
        {
            Assert.Equal(1, AppIntegrationCatalog.ScoreComposer("chatgpt", "", label));
            Assert.Equal(1, AppIntegrationCatalog.ScoreComposer(
                AppIntegrationCatalog.TryGetById("chatgpt", out var gpt) ? gpt.Focus : ComposerFocusProfile.Generic,
                "",
                "",
                label));
        }
        Assert.Equal(0, AppIntegrationCatalog.ScoreComposer("chatgpt", "", "Search or ask a follow-up"));
        Assert.Equal(2, AppIntegrationCatalog.ScoreComposer("generic", "message-input", ""));
        Assert.True(AppIntegrationCatalog.ScoreComposer("wechat", "", "编辑消息") > 0);
        Assert.True(AppIntegrationCatalog.ScoreComposer("antigravity", "", "Message input") > 0);
        Assert.True(AppIntegrationCatalog.ScoreComposer("claude", "", "Reply to Claude") > 0);
        Assert.True(AppIntegrationCatalog.ScoreComposer("deepseek", "", "描述你想要构建的内容...") > 0);
        Assert.True(AppIntegrationCatalog.ScoreComposer("workbuddy", "", "给 WorkBuddy 发送消息") > 0);
        Assert.Equal(0, AppIntegrationCatalog.ScoreComposer("chatgpt", "", "Search chats"));

        Assert.True(AppIntegrationCatalog.TryGetById("chatgpt", out var chatgpt));
        Assert.True(chatgpt.MatchesAdjacentButtons(["听写", "发送"]));
        Assert.False(chatgpt.MatchesAdjacentButtons(["发送"]));

        Assert.True(AppIntegrationCatalog.TryGetById("workbuddy", out var workbuddy));
        Assert.True(workbuddy.MatchesAdjacentButtons(["发送"]));
        Assert.True(workbuddy.MatchesAdjacentButtons(["语音输入"]));
        Assert.False(workbuddy.MatchesAdjacentButtons(["新建任务"]));

        Assert.True(AppIntegrationCatalog.TryGetById("deepseek", out var deepseek));
        Assert.True(deepseek.MatchesAdjacentButtons(["发送消息"]));
        Assert.True(deepseek.MatchesAdjacentButtons(["Send message"]));
        Assert.False(deepseek.MatchesAdjacentButtons(["新建会话"]));
        Assert.Equal(ComposerAdjacentButtonMode.AnyComposerButton, deepseek.Focus.AdjacentButtonMode);
        Assert.True(deepseek.Focus.AllowLowerHalfWideFallback);
        Assert.True(deepseek.Focus.PreferStructuralEditRanking);
        Assert.Contains(ComposerControlKind.Edit, deepseek.Focus.ScanControlKinds);
        Assert.True(AppIntegrationCatalog.ScoreComposer("deepseek", "", "Describe what you want to build...") > 0);
        Assert.Contains("DeepSeek Harness.exe", deepseek.Launch.ExecutableNames);
        Assert.Contains("DeepSeek.exe", deepseek.Launch.ExecutableNames);

        Assert.True(AppIntegrationCatalog.TryGetById("antigravity", out var antigravity));
        Assert.Equal(new AppNativeVoicePreset("Ctrl+M", AppNativeVoiceGestureMode.Toggle), antigravity.DefaultNativeVoice);

        Assert.Equal(new AppNativeVoicePreset("Ctrl+Shift+D", AppNativeVoiceGestureMode.Toggle), chatgpt.DefaultNativeVoice);
        Assert.Equal(["ChatGPT", "Codex"], chatgpt.Launch.ProcessNames);
        Assert.Equal(["ChatGPT.exe", "Codex.exe"], chatgpt.Launch.ExecutableNames);
        Assert.True(AppIntegrationCatalog.TryGetByProcessName("Codex", out var codexMatch));
        Assert.Same(chatgpt, codexMatch);

        Assert.Equal(new AppNativeVoicePreset("Ctrl+D", AppNativeVoiceGestureMode.Toggle), workbuddy.DefaultNativeVoice);
    }

    [Fact]
    public void WeChat_ConfiguresCoordinateFallbackWithDpiAndBottomInsetCap()
    {
        Assert.True(AppIntegrationCatalog.TryGetById("wechat", out var wechat));
        var fallback = Assert.IsType<ComposerCoordinateFallback>(wechat.Focus.CoordinateFallback);
        Assert.Equal(0.68, fallback.HorizontalRatio);
        Assert.Equal(0.85, fallback.VerticalRatio);
        Assert.Equal(320, fallback.MinimumWindowWidth);
        Assert.Equal(400, fallback.MinimumWindowHeight);
        Assert.Equal(100, fallback.MaximumBottomInset);

        // Normal window (1000x700 at 100% DPI): min(700 * 0.15 = 105, 100) = 100.
        Assert.True(fallback.TryComputeFocusPoint(100, 50, 1100, 750, dpiScale: 1.0, out int x, out int y));
        Assert.Equal(780, x);
        Assert.Equal(650, y);

        // Narrow eligible window (320x400 at 100% DPI): min(400 * 0.15 = 60, 100) = 60.
        Assert.True(fallback.TryComputeFocusPoint(0, 0, 320, 400, dpiScale: 1.0, out x, out y));
        Assert.Equal(218, x);
        Assert.Equal(340, y);

        // Too-small windows rejected.
        Assert.False(fallback.TryComputeFocusPoint(0, 0, 300, 400, dpiScale: 1.0, out _, out _));
        Assert.False(fallback.TryComputeFocusPoint(0, 0, 320, 350, dpiScale: 1.0, out _, out _));

        // Fullscreen (2560x1440 at 100% DPI): bottom inset capped at 100px (not 216px).
        Assert.True(fallback.TryComputeFocusPoint(0, 0, 2560, 1440, dpiScale: 1.0, out x, out y));
        Assert.Equal(1741, x);
        Assert.Equal(1340, y);

        // HiDPI 1.5x: minimum size 480x600, max bottom inset 150px.
        Assert.False(fallback.TryComputeFocusPoint(0, 0, 400, 600, dpiScale: 1.5, out _, out _));
        Assert.True(fallback.TryComputeFocusPoint(0, 0, 1500, 1200, dpiScale: 1.5, out x, out y));
        Assert.Equal(1020, x);
        Assert.Equal(1050, y);

        // HiDPI 2.0x: minimum size 640x800, max bottom inset 200px.
        Assert.False(fallback.TryComputeFocusPoint(0, 0, 639, 800, dpiScale: 2.0, out _, out _));
        Assert.True(fallback.TryComputeFocusPoint(0, 0, 2560, 1440, dpiScale: 2.0, out x, out y));
        Assert.Equal(1741, x);
        Assert.Equal(1240, y);
    }

    [Fact]
    public void DeepSeek_ScansDocumentAndCustomAndScoresLabelsAndHelpText()
    {
        Assert.True(AppIntegrationCatalog.TryGetById("deepseek", out var deepseek));
        Assert.Contains(ComposerControlKind.Edit, deepseek.Focus.ScanControlKinds);
        Assert.Contains(ComposerControlKind.Document, deepseek.Focus.ScanControlKinds);
        Assert.Contains(ComposerControlKind.Custom, deepseek.Focus.ScanControlKinds);
        Assert.Contains(ComposerControlKind.Edit, deepseek.Focus.FallbackControlKinds);
        Assert.Contains(ComposerControlKind.Document, deepseek.Focus.FallbackControlKinds);
        Assert.Contains(ComposerControlKind.Custom, deepseek.Focus.FallbackControlKinds);

        Assert.True(AppIntegrationCatalog.ScoreComposer("deepseek", "", "Message or run a task...") > 0);
        Assert.True(AppIntegrationCatalog.ScoreComposer("deepseek", "", "给 DeepSeek 发送消息") > 0);
        Assert.True(AppIntegrationCatalog.ScoreComposer("deepseek", "", "向 DeepSeek 发送消息") > 0);
        Assert.True(AppIntegrationCatalog.ScoreComposer("deepseek", "", "发送消息或运行任务") > 0);
        Assert.True(AppIntegrationCatalog.ScoreComposer(deepseek.Focus, "", "", "Message or run a task...") > 0);
        Assert.True(AppIntegrationCatalog.ScoreComposer(deepseek.Focus, "", "", "给 DeepSeek 发送消息") > 0);
        Assert.Equal(0, AppIntegrationCatalog.ScoreComposer(deepseek.Focus, "", "Search messages", "Message or run a task..."));
        Assert.Equal(0, AppIntegrationCatalog.ScoreComposer(deepseek.Focus, "", "Search messages", null));

        // HelpText with search wording must not exclude a composer matched by AutomationId or Name.
        Assert.True(AppIntegrationCatalog.TryGetById("chatgpt", out var chatgpt));
        Assert.Equal(2, AppIntegrationCatalog.ScoreComposer(chatgpt.Focus, "prompt-textarea", "", "Search or ask anything"));
        Assert.Equal(1, AppIntegrationCatalog.ScoreComposer(deepseek.Focus, "", "Message DeepSeek", "搜索或输入消息"));
        Assert.Equal(1, AppIntegrationCatalog.ScoreComposer(chatgpt.Focus, "", "Ask anything", "Search or ask anything"));
        // HelpText alone with excluded wording must not match.
        Assert.Equal(0, AppIntegrationCatalog.ScoreComposer(chatgpt.Focus, "", "", "Search chats"));
        // Sensitive HelpText still blocks matching even when Name matches.
        Assert.Equal(0, AppIntegrationCatalog.ScoreComposer(deepseek.Focus, "", "Message DeepSeek", "Enter your password"));
        Assert.Equal(0, AppIntegrationCatalog.ScoreComposer(deepseek.Focus, "", "Message DeepSeek", "请输入验证码"));

        Assert.True(deepseek.MatchesAdjacentButtons(["Submit"]));
        Assert.True(deepseek.MatchesAdjacentButtons(["提交"]));
    }
}
