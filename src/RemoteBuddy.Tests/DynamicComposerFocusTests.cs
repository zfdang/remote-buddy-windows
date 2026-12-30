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
        var expanded = changed with { NormalizedFrame = frame with { Y = 0.66, Height = 0.15 } };
        Assert.True(Passes(expanded));
        Assert.Equal(0, Best(expanded));
        Assert.Equal(-1, Best(expanded with { NormalizedFrame = frame with { Y = 0.60, Height = 0.15 } }));
        Assert.Equal(-1, Best(expanded with { NormalizedFrame = frame with { Y = 0.51, Height = 0.30 } }));

        target.AriaRole = "textbox";
        var conflictingRole = expanded with { AriaRole = "combobox" };
        Assert.False(Passes(conflictingRole));
        Assert.Equal(-1, Best(conflictingRole));
        var resized = changed with
        {
            NormalizedFrame = frame with { X = 0.22, Width = 0.58 },
            AriaRole = "textbox", ClassName = "OrcaComposer"
        };
        Assert.False(Passes(resized));
        target.ClassName = "OrcaComposer";
        Assert.True(Passes(resized));
        Assert.Equal(0, Best(resized));
        Assert.Equal(-1, Best(resized, resized));
        Assert.Equal(-1, Best(resized with { Name = "Search" }));
        Assert.Equal(-1, Best(resized with { ClassName = "Other" }));
        var search = changed with { Name = "Search", AriaRole = "textbox" };
        Assert.False(Passes(search));
        Assert.Equal(-1, Best(search));
        target.Name = "…";
        target.HelpText = "!?";
        var classOnly = resized with { NormalizedFrame = null };
        Assert.True(Passes(classOnly));
        Assert.Equal(0, Best(classOnly));
        target.Name = "Ask anything";
        target.AutomationId = "composer";
        Assert.False(Passes(changed));
        Assert.Equal(-1, Best(changed));
    }
}
