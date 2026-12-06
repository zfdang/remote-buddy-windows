// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;
using Xunit;

namespace RemoteBuddy.Tests;

public class RemoteCatalogTests
{
    [Fact]
    public void Catalog_CoversEveryRemoteModel_WithValidMetadataAndLayouts()
    {
        var concreteModels = Enum.GetValues<RemoteModelType>()
            .Where(model => model != RemoteModelType.Unknown)
            .ToArray();

        Assert.Equal(concreteModels.Length, RemoteCatalog.All.Count);

        string previousLanguage = AppLocalization.LanguageSetting;
        try
        {
            foreach (string lang in new[] { AppLocalization.ChineseCode, AppLocalization.EnglishCode })
            {
                AppLocalization.SetLanguage(lang);
                foreach (var model in Enum.GetValues<RemoteModelType>())
                {
                    var def = RemoteCatalog.Get(model);
                    Assert.Equal(model, def.ModelType);
                    Assert.StartsWith("/Resources/", def.IllustrationResourcePath, StringComparison.Ordinal);
                    Assert.False(string.IsNullOrWhiteSpace(def.GetDisplayName()));
                    Assert.False(string.IsNullOrWhiteSpace(def.GetMappingDeviceNote()));

                    var guide = def.GetUsageGuide();
                    Assert.False(string.IsNullOrWhiteSpace(guide.Title));
                    Assert.NotEmpty(guide.Steps);
                    Assert.All(guide.Steps, step => Assert.False(string.IsNullOrWhiteSpace(step)));

                    var canvas = def.MappingCanvas;
                    Assert.True(canvas.CanvasHeight > 0);
                    Assert.True(canvas.RemoteSize.Width > 0);
                    Assert.True(canvas.RemoteSize.Height > 0);
                    Assert.NotEmpty(canvas.ButtonPlacements);
                    Assert.Equal(canvas.ButtonPlacements.Count, canvas.ButtonPlacements.Select(p => p.Button).Distinct().Count());

                    var mappings = def.CreateDefaultMappings();
                    Assert.NotEmpty(mappings);
                    Assert.NotEmpty(def.CommonPhraseLayout.ExtraButtonRows);
                }
            }
        }
        finally
        {
            AppLocalization.SetLanguage(previousLanguage);
        }
    }

    [Fact]
    public void RemoteButtonMetadata_CoversEveryNonNoneButton_AndPhraseKeysRoundTrip()
    {
        foreach (var button in Enum.GetValues<RemoteButton>().Where(b => b != RemoteButton.None))
        {
            Assert.False(string.IsNullOrWhiteSpace(RemoteButtonMetadata.GetDisplayName(button)));
            Assert.False(string.IsNullOrWhiteSpace(RemoteButtonMetadata.GetOnboardingFriendlyName(button)));
            Assert.False(string.IsNullOrWhiteSpace(RemoteButtonMetadata.GetShortGlyph(button)));
        }

        foreach (var button in RemoteButtonMetadata.AllPhraseButtons)
        {
            string? key = CommonPhraseStore.ToKey(button);
            Assert.False(string.IsNullOrWhiteSpace(key));
            Assert.True(CommonPhraseStore.TryFromKey(key, out var roundTripped));
            Assert.Equal(button, roundTripped);
        }
    }
}
