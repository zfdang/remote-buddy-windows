// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Integrations;
using Xunit;

namespace RemoteBuddy.Tests;

public class DynamicComposerFocusTests
{
    [Theory]
    [InlineData(CustomIntegrationUiaMatcher.ControlTypeEdit)]
    [InlineData(CustomIntegrationUiaMatcher.ControlTypeDocument)]
    public void ChangedPromptRequiresUniqueMatchingStructure(int type)
    {
        var frame = new NormalizedAccessibilityFrame(0.1, 0.75, 0.7, 0.06);
        var target = new CustomIntegrationUiaTarget
        {
            ControlType = type, Name = "有问题尽管问", HelpText = "Ask anything",
            AncestorControlTypes = [50026, 50033], NormalizedFrame = frame
        };
        var changed = new CustomIntegrationUiaCandidate(
            ControlType: type, LocalizedControlType: null, AutomationId: null,
            Name: "帮我总结", HelpText: null, ClassName: null, AriaRole: null, Context: null,
            AncestorControlTypes: [50026, 50033], NormalizedFrame: frame with { X = 0.102 },
            IsEnabled: true, IsOffscreen: false, IsPassword: false);
        bool Passes(CustomIntegrationUiaCandidate c) => CustomIntegrationUiaMatcher.PassesCachedPreFilter(
            target, c.ControlType, c.AutomationId, c.Name, c.HelpText, c.ClassName, c.AriaRole,
            c.NormalizedFrame, c.IsEnabled, c.IsOffscreen, c.IsPassword);
        int Best(params CustomIntegrationUiaCandidate[] candidates) =>
            CustomIntegrationUiaMatcher.SelectBestCandidateIndex(target, candidates, out _, out _);

        Assert.True(Passes(changed));
        Assert.Equal(0, Best(changed));
        Assert.Equal(0, Best(changed with { Name = null }));
        Assert.Equal(-1, CustomIntegrationUiaMatcher.SelectBestCandidateIndex(
            target, [changed, changed with { Name = null }], out _, out bool ambiguous));
        Assert.True(ambiguous);
        Assert.Equal(1, Best(changed, changed with { Name = target.Name }));
        Assert.Equal(-1, Best(changed with { AncestorControlTypes = [50001, 50033] }));
        Assert.Equal(-1, Best(changed with { IsPassword = true }));
        Assert.Equal(-1, Best(changed with { NormalizedFrame = null }));
        var adjacent = changed with { NormalizedFrame = frame with { Y = 0.82 } };
        Assert.False(Passes(adjacent));
        Assert.Equal(-1, Best(adjacent));
        target.AriaRole = "textbox";
        var search = changed with { Name = "Search", AriaRole = "textbox" };
        Assert.False(Passes(search));
        Assert.Equal(-1, Best(search));
        target.AutomationId = "composer";
        Assert.False(Passes(changed));
        Assert.Equal(-1, Best(changed));
    }
}
