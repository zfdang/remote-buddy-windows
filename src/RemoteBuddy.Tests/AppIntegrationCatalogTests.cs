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
}
