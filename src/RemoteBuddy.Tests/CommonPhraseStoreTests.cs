// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using RemoteBuddy.App.ViewModels;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Models;
using Xunit;

namespace RemoteBuddy.Tests;

public sealed class CommonPhraseStoreTests : IDisposable
{
    private readonly string _tempDir;

    public CommonPhraseStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "rb-phrases-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void Store_Initializes12BuiltInsAndModelButtons()
    {
        var store = new CommonPhraseStore(Path.Combine(_tempDir, "phrases.json"));
        Assert.Equal(12, store.Archive.Entries.Count);
        Assert.Equal("好的", store.GetPhrase(RemoteButton.Ok)?.Text);
        Assert.Equal("继续", store.GetPhrase(RemoteButton.Left)?.Text);
        Assert.Equal("按这个方案执行", store.GetPhrase(RemoteButton.Right)?.Text);
        Assert.Equal("解释清楚一点", store.GetPhrase(RemoteButton.Up)?.Text);
        Assert.Equal("先给我一个计划", store.GetPhrase(RemoteButton.Down)?.Text);

        Assert.Contains(RemoteButton.YouTube, CommonPhraseStore.GetButtons(RemoteModelType.GoogleG9N9N));
        Assert.Contains(RemoteButton.Custom, CommonPhraseStore.GetButtons(RemoteModelType.GoogleGY3LE));
        Assert.True(CommonPhraseStore.SupportsBaseButtons(RemoteModelType.GoogleG9N9N));
        Assert.True(CommonPhraseStore.SupportsBaseButtons(RemoteModelType.GoogleGY3LE));

        Assert.True(CommonPhraseStore.SupportsBaseButtons(RemoteModelType.XiaomiRC003));
        Assert.Contains(RemoteButton.Ok, CommonPhraseStore.GetButtons(RemoteModelType.XiaomiRC003));
        Assert.Contains(RemoteButton.Up, CommonPhraseStore.GetButtons(RemoteModelType.XiaomiRC003));
        Assert.Contains(RemoteButton.Menu, CommonPhraseStore.GetButtons(RemoteModelType.XiaomiRC003));

        Assert.True(CommonPhraseStore.SupportsBaseButtons(RemoteModelType.T1Remote));
        Assert.Contains(RemoteButton.Ok, CommonPhraseStore.GetButtons(RemoteModelType.T1Remote));
        Assert.DoesNotContain(RemoteButton.Power, CommonPhraseStore.GetButtons(RemoteModelType.T1Remote));
        Assert.Contains(RemoteButton.Menu, CommonPhraseStore.GetButtons(RemoteModelType.T1Remote));
    }

    [Fact]
    public void EditingBuiltInForksToUserEntryAndRebindsAssignedButtons()
    {
        string path = Path.Combine(_tempDir, "phrases.json");
        var store = new CommonPhraseStore(path);

        string newId = store.SavePhrase(new CommonPhrase { Label = "收到", Text = "收到，马上处理" }, "builtin-1");
        Assert.StartsWith("user-", newId);
        Assert.Equal("收到，马上处理", store.GetPhrase(RemoteButton.Ok)?.Text);

        var reloaded = new CommonPhraseStore(path);
        Assert.Equal("收到，马上处理", reloaded.GetPhrase(RemoteButton.Ok)?.Text);
    }

    [Fact]
    public void ExportImportRoundTrip_AndValidationRejectsInvalidData()
    {
        var store = new CommonPhraseStore(Path.Combine(_tempDir, "phrases.json"));
        string addedId = store.SavePhrase(new CommonPhrase { Label = "测试", Text = "测试内容 " }, null);
        store.Assign(RemoteButton.Home, addedId);

        string exported = store.ExportJson();
        Assert.Contains("remote.zfdang.com", exported);

        var secondStore = new CommonPhraseStore(Path.Combine(_tempDir, "phrases2.json"));
        secondStore.ImportJson(exported);
        Assert.Equal("测试内容 ", secondStore.GetPhrase(RemoteButton.Home)?.Text);
        Assert.Equal(CommonPhraseBoundaryWhitespace.TrailingOnly,
            CommonPhrase.GetBoundaryWhitespaceState(secondStore.GetPhrase(RemoteButton.Home)?.Text));

        Assert.Throws<InvalidDataException>(() => secondStore.ImportJson("{ \"schemaVersion\": 99, \"entries\": [] }"));
    }

    [Fact]
    public async Task LargestLegalArchive_CanBeExportedAndImportedFromFile()
    {
        string text = new string('中', CommonPhrase.MaximumTextLength - 2) + "𠮷";
        var entries = Enumerable.Range(0, CommonPhraseStore.MaximumEntries).Select(index => new CommonPhrase
        {
            Id = $"{index:D3}" + new string('中', CommonPhrase.MaximumIdLength - 3),
            Label = new string('&', CommonPhrase.MaximumLabelLength),
            Text = text
        }).ToList();
        var archive = new CommonPhraseArchive { Entries = entries, Bindings = { ["home"] = entries[0].Id } };
        var source = new CommonPhraseStore(Path.Combine(_tempDir, "source.json"));
        source.ImportJson(System.Text.Json.JsonSerializer.Serialize(archive));
        string exportedFile = Path.Combine(_tempDir, "exported.json");
        var exporting = new CommonPhrasesViewModel(source, () => null, () => { });
        await exporting.ExportFileAsync(exportedFile);

        Assert.False(exporting.IsStatusError);
        Assert.InRange(new FileInfo(exportedFile).Length, 4_000_001L, CommonPhraseStore.MaximumImportBytes);

        var destination = new CommonPhraseStore(Path.Combine(_tempDir, "restored.json"));
        var importing = new CommonPhrasesViewModel(destination, () => null, () => { });
        await importing.ImportFileAsync(exportedFile);

        Assert.False(importing.IsStatusError);
        Assert.Equal(CommonPhraseStore.MaximumEntries, destination.Archive.Entries.Count);
        Assert.Equal(text, destination.GetPhrase(RemoteButton.Home)?.Text);
    }

    [Fact]
    public void EditingAfterMalformedArchivePreservesOriginalBytes()
    {
        string path = Path.Combine(_tempDir, "phrases.json");
        var original = new CommonPhraseStore(path);
        original.SavePhrase(new CommonPhrase { Label = "保留", Text = "可以恢复的内容" }, null);
        File.AppendAllText(path, "invalid trailing data");
        byte[] damagedBytes = File.ReadAllBytes(path);

        var store = new CommonPhraseStore(path);
        var vm = new CommonPhrasesViewModel(store, () => null, () => { });
        Assert.True(store.HasDamagedArchive);
        Assert.True(vm.HasArchiveNotice);
        Assert.Null(store.DamagedArchiveBackupPath);
        Assert.Equal(damagedBytes, File.ReadAllBytes(path));

        store.SavePhrase(new CommonPhrase { Label = "新的", Text = "新的内容" }, null);

        string backup = Assert.IsType<string>(store.DamagedArchiveBackupPath);
        Assert.Equal(damagedBytes, File.ReadAllBytes(backup));
        Assert.Contains(Path.GetFileName(backup), vm.ArchiveNotice);
        Assert.Contains(new CommonPhraseStore(path).Archive.Entries, phrase => phrase.Text == "新的内容");
    }

    [Fact]
    public void UnreadableArchiveBlocksWritesUntilItCanBeRead()
    {
        string path = Path.Combine(_tempDir, "phrases.json");
        var original = new CommonPhraseStore(path);
        original.SavePhrase(new CommonPhrase { Label = "保留", Text = "原有短语" }, null);

        CommonPhraseStore store;
        CommonPhrasesViewModel vm;
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            store = new CommonPhraseStore(path);
            vm = new CommonPhrasesViewModel(store, () => null, () => { });
            Assert.True(vm.IsArchiveReadBlocked);
            Assert.NotNull(vm.SelectedPhraseId);
            Assert.False(vm.CanDelete);
            string statusBeforeDelete = vm.StatusMessage;
            vm.DeletePhrase();
            Assert.Equal(statusBeforeDelete, vm.StatusMessage);
            Assert.Throws<IOException>(() => store.Move("builtin-1", 1));
            Assert.False(store.RetryRead());
        }

        vm.RetryArchiveReadCommand.Execute(null);
        Assert.False(vm.IsArchiveReadBlocked);
        Assert.False(vm.HasArchiveNotice);
        Assert.Contains(store.Archive.Entries, phrase => phrase.Text == "原有短语");
        Assert.Null(store.DamagedArchiveBackupPath);
    }

    [Fact]
    public void ReorderWriteFailurePreservesOrderAndEditorState()
    {
        string path = Path.Combine(_tempDir, "phrases.json");
        var store = new CommonPhraseStore(path);
        var vm = new CommonPhrasesViewModel(store, () => null, () => { });
        var originalOrder = store.Archive.Entries.Select(phrase => phrase.Id).ToArray();
        string? originalSelection = vm.SelectedPhraseId;
        vm.EditText = "尚未保存的编辑";
        Directory.CreateDirectory(path);

        vm.MoveDownCommand.Execute(null);

        Assert.Equal(originalOrder, store.Archive.Entries.Select(phrase => phrase.Id));
        Assert.Equal(originalSelection, vm.SelectedPhraseId);
        Assert.Equal("尚未保存的编辑", vm.EditText);
        Assert.True(vm.IsStatusError);

        Directory.Delete(path);
        vm.MoveDownCommand.Execute(null);
        Assert.Equal(originalSelection, store.Archive.Entries[1].Id);
        Assert.False(vm.IsStatusError);
    }

    [Fact]
    public void Routing_ClaimsInsertAndExitButtons_AndConsumesHeldReleases()
    {
        var routing = new CommonPhraseRouting();
        routing.Open("hid:01", CommonPhraseStore.GetButtons(RemoteModelType.GoogleG9N9N));

        Assert.True(routing.Claims(RemoteButton.Ok, "hid:01"));
        Assert.True(routing.Claims(RemoteButton.Back, "hid:01"));
        Assert.True(routing.Claims(RemoteButton.PlayPause, "hid:01"));
        Assert.False(routing.Claims(RemoteButton.None, "hid:01"));
        Assert.False(routing.Claims(RemoteButton.Ok, "hid:02"));

        var insert = routing.Handle(RemoteButton.Ok, isDown: true, "hid:01");
        Assert.Equal(CommonPhraseRoutingAction.Insert, insert.Action);
        Assert.Equal(RemoteButton.Ok, insert.Button);

        // Held release after selection must still be consumed
        Assert.True(routing.Claims(RemoteButton.Ok, "hid:01"));
        var release = routing.Handle(RemoteButton.Ok, isDown: false, "hid:01");
        Assert.Equal(CommonPhraseRoutingAction.Consumed, release.Action);
        Assert.False(routing.Claims(RemoteButton.Ok, "hid:01"));

        // G9N9N Power is a phrase slot and consumes its release after insertion.
        routing.Open("hid:g9", CommonPhraseStore.GetButtons(RemoteModelType.GoogleG9N9N));
        Assert.Contains(RemoteButton.Power, CommonPhraseStore.GetButtons(RemoteModelType.GoogleG9N9N));
        var power = routing.Handle(RemoteButton.Power, true, "hid:g9");
        Assert.Equal(CommonPhraseRoutingAction.Insert, power.Action);
        Assert.Equal(RemoteButton.Power, power.Button);
        Assert.Equal(CommonPhraseRoutingAction.Consumed, routing.Handle(RemoteButton.Power, false, "hid:g9").Action);
        routing.Open("hid:g9", CommonPhraseStore.GetButtons(RemoteModelType.GoogleG9N9N));
        Assert.Equal(CommonPhraseRoutingAction.Close, routing.Handle(RemoteButton.Back, true, "hid:g9").Action);

        // Any button outside the panel also dismisses and swallows its release.
        routing.Open("hid:g9", CommonPhraseStore.GetButtons(RemoteModelType.GoogleG9N9N));
        Assert.Equal(CommonPhraseRoutingAction.Unhandled, routing.Handle(RemoteButton.Home, false, "hid:g9").Action);
        Assert.Equal(CommonPhraseRoutingAction.Close, routing.Handle(RemoteButton.PlayPause, true, "hid:g9").Action);
        Assert.Equal(CommonPhraseRoutingAction.Consumed, routing.Handle(RemoteButton.PlayPause, false, "hid:g9").Action);

        // A different input source cannot dismiss someone else's overlay.
        routing.Open("hid:mi", CommonPhraseStore.GetButtons(RemoteModelType.XiaomiRC003));
        Assert.Equal(CommonPhraseRoutingAction.Unhandled, routing.Handle(RemoteButton.Back, true, "hid:other").Action);
        Assert.True(routing.Claims(RemoteButton.Ok, "hid:mi"));
        Assert.True(routing.Claims(RemoteButton.Up, "hid:mi"));
        Assert.True(routing.Claims(RemoteButton.Menu, "hid:mi"));
        Assert.True(routing.Claims(RemoteButton.Back, "hid:mi"));
    }

    [Fact]
    public void CommonPhraseRouting_CancelHeldButton_ClearsOnlyTargetedSourceAndButton()
    {
        var routing = new CommonPhraseRouting();
        routing.Open("hid:a", CommonPhraseStore.GetButtons(RemoteModelType.GoogleG9N9N));
        Assert.Equal(CommonPhraseRoutingAction.Close, routing.Handle(RemoteButton.Back, true, "hid:a").Action);
        routing.Open("hid:a", CommonPhraseStore.GetButtons(RemoteModelType.GoogleG9N9N));
        Assert.Equal(CommonPhraseRoutingAction.Insert, routing.Handle(RemoteButton.Home, true, "hid:a").Action);
        routing.Open("hid:b", CommonPhraseStore.GetButtons(RemoteModelType.GoogleG9N9N));
        Assert.Equal(CommonPhraseRoutingAction.Close, routing.Handle(RemoteButton.Back, true, "hid:b").Action);

        Assert.True(routing.CancelHeldButton(RemoteButton.Back, "hid:a"));
        Assert.False(routing.CancelHeldButton(RemoteButton.Back, "hid:a"));

        // Only (hid:a, Back) is cleared; other buttons and sources remain held.
        Assert.False(routing.Claims(RemoteButton.Back, "hid:a"));
        Assert.True(routing.Claims(RemoteButton.Home, "hid:a"));
        Assert.True(routing.Claims(RemoteButton.Back, "hid:b"));
    }

    [Fact]
    public void CommonPhrasesViewModel_AssignAndSearchWorkTogether()
    {
        var store = new CommonPhraseStore(Path.Combine(_tempDir, "phrases-vm.json"));
        bool returned = false;
        var vm = new CommonPhrasesViewModel(store, () => RemoteModelType.XiaomiRC003, () => returned = true);

        Assert.True(vm.ShowBasePadButtons);
        Assert.Equal(3, vm.ExtraButtonRows.Count);
        Assert.Null(vm.ExtraButtonRows[0].Left);
        Assert.Equal(RemoteButton.VolumeUp, vm.ExtraButtonRows[0].Right?.Button);
        Assert.Equal(RemoteButton.Home, vm.ExtraButtonRows[1].Left?.Button);
        Assert.Equal(RemoteButton.VolumeDown, vm.ExtraButtonRows[1].Right?.Button);
        Assert.Equal(RemoteButton.Menu, vm.ExtraButtonRows[2].Left?.Button);
        Assert.Equal(RemoteButton.LiveTv, vm.ExtraButtonRows[2].Right?.Button);

        vm.SelectPosition(RemoteButton.LiveTv);
        vm.ChoosePhrase("builtin-12");
        Assert.Equal("builtin-12", store.GetPhrase(RemoteButton.LiveTv)?.Id);

        vm.SearchText = "补充";
        Assert.Single(vm.FilteredPhrases);

        vm.Return();
        Assert.True(returned);
    }

    [Fact]
    public void Gy3leExtraRowsAndStarImportAlias_WorkCleanly()
    {
        var rows = CommonPhraseStore.GetExtraButtonRows(RemoteModelType.GoogleGY3LE);
        Assert.Equal(3, rows.Count);
        Assert.Equal([RemoteButton.Mute, RemoteButton.Home], rows[0]);
        Assert.Equal([RemoteButton.YouTube, RemoteButton.Netflix], rows[1]);
        Assert.Equal([RemoteButton.Power, RemoteButton.Custom], rows[2]);

        Assert.True(CommonPhraseStore.TryFromKey("star", out var mapped));
        Assert.Equal(RemoteButton.Custom, mapped);
        Assert.Equal("custom", CommonPhraseStore.ToKey(RemoteButton.Custom));

        var store = new CommonPhraseStore(Path.Combine(_tempDir, "star-import.json"));
        const string macImportJson = """
        {
          "schemaVersion": 2,
          "entries": [
            { "id": "user-star", "label": "星标语", "text": "来自 macOS 的常用语" }
          ],
          "bindings": {
            "star": "user-star"
          }
        }
        """;
        store.ImportJson(macImportJson);
        Assert.Equal("来自 macOS 的常用语", store.GetPhrase(RemoteButton.Custom)?.Text);
    }

    [Fact]
    public void CommonPhrasesViewModel_SelectedPhraseLabel_ReflectsSavedLabelDespiteUnsavedEdits()
    {
        var store = new CommonPhraseStore(Path.Combine(_tempDir, "phrases-saved-label.json"));
        var vm = new CommonPhrasesViewModel(store, () => RemoteModelType.XiaomiRC003, () => { });

        vm.ChoosePhrase("builtin-1");
        string savedLabel = store.Archive.Entries.First(e => e.Id == "builtin-1").Label;
        Assert.Equal(savedLabel, vm.SelectedPhraseLabel);

        vm.EditLabel = "Unsaved Rename";
        Assert.Equal(savedLabel, vm.SelectedPhraseLabel);

        vm.EditLabel = string.Empty;
        Assert.Equal(savedLabel, vm.SelectedPhraseLabel);

        vm.NewPhrase();
        Assert.Equal(string.Empty, vm.SelectedPhraseLabel);
    }

    [Theory]
    [InlineData(498)]
    [InlineData(499)]
    [InlineData(500)]
    public void UpgradingNearCapacity_PreservesUserEntriesAndOnlyBindsAddedBuiltIns(int existingCount)
    {
        string path = Path.Combine(_tempDir, $"near-capacity-{existingCount}.json");
        var userEntries = Enumerable.Range(0, existingCount).Select(i => new CommonPhrase
        {
            Id = $"user-{i}",
            Label = $"短语{i}",
            Text = $"自定义内容 {i}"
        }).ToList();

        var legacyArchive = new CommonPhraseArchive
        {
            SchemaVersion = 2,
            Entries = userEntries,
            Bindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["ok"] = "user-1"
            },
            BuiltInIDs = Enumerable.Range(1, 9).Select(i => $"builtin-{i}").ToList(),
            BuiltInBindingKeys =
            [
                "ok", "left", "right", "up", "down",
                "home", "mute", "volume_up", "menu", "youtube", "volume_down", "netflix"
            ]
        };

        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(legacyArchive));
        byte[] originalBytes = File.ReadAllBytes(path);

        var upgraded = new CommonPhraseStore(path);

        Assert.False(upgraded.HasDamagedArchive);
        Assert.False(upgraded.IsReadBlocked);
        Assert.Null(upgraded.DamagedArchiveBackupPath);
        Assert.Equal(CommonPhraseStore.MaximumEntries, upgraded.Archive.Entries.Count);
        for (int i = 0; i < existingCount; i++)
        {
            Assert.Equal(userEntries[i].Id, upgraded.Archive.Entries[i].Id);
            Assert.Equal(userEntries[i].Label, upgraded.Archive.Entries[i].Label);
            Assert.Equal(userEntries[i].Text, upgraded.Archive.Entries[i].Text);
        }

        Assert.Equal("user-1", upgraded.GetPhrase(RemoteButton.Ok)?.Id);
        Assert.Equal(existingCount < 500 ? "builtin-10" : null, upgraded.GetPhrase(RemoteButton.LiveTv)?.Id);
        Assert.Equal(existingCount < 500 ? "builtin-10" : null, upgraded.GetPhrase(RemoteButton.Input)?.Id);
        Assert.Equal(existingCount < 499 ? "builtin-11" : null, upgraded.GetPhrase(RemoteButton.Power)?.Id);
        Assert.DoesNotContain(upgraded.Archive.Entries, e => e.Id == "builtin-12");
        Assert.Equal(originalBytes, File.ReadAllBytes(path));

        upgraded.Assign(RemoteButton.Ok, "user-2");
        var reopened = new CommonPhraseStore(path);

        Assert.False(reopened.HasDamagedArchive);
        Assert.Null(upgraded.DamagedArchiveBackupPath);
        Assert.Equal(upgraded.Archive.Entries.Select(e => e.Id), reopened.Archive.Entries.Select(e => e.Id));
        Assert.Equal("user-2", reopened.GetPhrase(RemoteButton.Ok)?.Id);
        Assert.Equal(existingCount < 500 ? "builtin-10" : null, reopened.GetPhrase(RemoteButton.LiveTv)?.Id);
        Assert.Equal(existingCount < 499 ? "builtin-11" : null, reopened.GetPhrase(RemoteButton.Power)?.Id);
    }

    [Fact]
    public void LoadingFullArchiveWithoutBuiltInIds_PreservesAllUserEntriesWithoutReset()
    {
        string path = Path.Combine(_tempDir, "full-legacy.json");
        var userEntries = Enumerable.Range(0, CommonPhraseStore.MaximumEntries).Select(i => new CommonPhrase
        {
            Id = $"user-{i}",
            Label = $"词条{i}",
            Text = $"正文 {i}"
        }).ToList();

        var legacyArchive = new CommonPhraseArchive
        {
            SchemaVersion = 2,
            Entries = userEntries,
            Bindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["ok"] = "user-0"
            },
            BuiltInIDs = null,
            BuiltInBindingKeys = null
        };

        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(legacyArchive));

        var store = new CommonPhraseStore(path);

        Assert.False(store.HasDamagedArchive);
        Assert.False(store.IsReadBlocked);
        Assert.Null(store.DamagedArchiveBackupPath);
        Assert.Equal(CommonPhraseStore.MaximumEntries, store.Archive.Entries.Count);
        Assert.Equal(userEntries.Select(e => e.Id), store.Archive.Entries.Select(e => e.Id));
        Assert.Equal("user-0", store.GetPhrase(RemoteButton.Ok)?.Id);
        Assert.Null(store.GetPhrase(RemoteButton.Power));
    }

    [Fact]
    public void ChangedSubscriberException_DoesNotFailSaveOrBlockOtherSubscribers()
    {
        string path = Path.Combine(_tempDir, "notify-error.json");
        var store = new CommonPhraseStore(path);
        long revisionBefore = store.Revision;
        int secondNotifications = 0;
        store.Changed += () => throw new InvalidOperationException("subscriber failure");
        store.Changed += () => secondNotifications++;

        string id = store.SavePhrase(new CommonPhrase { Label = "通知测试", Text = "内容" }, null);

        Assert.Equal(1, secondNotifications);
        Assert.Equal(revisionBefore + 1, store.Revision);
        var reloaded = new CommonPhraseStore(path);
        Assert.Contains(reloaded.Archive.Entries, e => e.Id == id && e.Text == "内容");
    }

    [Fact]
    public async Task ImportFileAsync_CancelsWhenArchiveChangedDuringRead()
    {
        string path = Path.Combine(_tempDir, "import-conflict.json");
        string exportPath = Path.Combine(_tempDir, "export.json");
        var store = new CommonPhraseStore(path);
        File.WriteAllText(exportPath, store.ExportJson());
        long staleRevision = store.Revision;

        string editedId = store.SavePhrase(new CommonPhrase { Label = "期间编辑", Text = "期间新增" }, null);
        var vm = new RemoteBuddy.App.ViewModels.CommonPhrasesViewModel(store, () => null, () => { });

        await vm.ImportFileAsync(exportPath, staleRevision);

        Assert.Contains("取消", vm.StatusMessage);
        Assert.True(vm.IsStatusError);
        Assert.Contains(store.Archive.Entries, e => e.Id == editedId && e.Text == "期间新增");
    }

    [Fact]
    public async Task ExportFileAsync_ReplacesExistingFileWithoutTempLeftovers()
    {
        string path = Path.Combine(_tempDir, "export.json");
        File.WriteAllText(path, "old export");
        var store = new CommonPhraseStore(Path.Combine(_tempDir, "phrases.json"));
        var vm = new RemoteBuddy.App.ViewModels.CommonPhrasesViewModel(store, () => null, () => { });

        await vm.ExportFileAsync(path);

        Assert.Contains("\"schemaVersion\": 2", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public async Task ExportFileAsync_LeavesNoTempFileWhenTargetIsNotWritable()
    {
        string path = Path.Combine(_tempDir, "export-target-dir");
        Directory.CreateDirectory(path);
        var store = new CommonPhraseStore(Path.Combine(_tempDir, "phrases.json"));
        var vm = new RemoteBuddy.App.ViewModels.CommonPhrasesViewModel(store, () => null, () => { });

        await vm.ExportFileAsync(path);

        Assert.True(vm.IsStatusError);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public void TryImportJson_DistinguishesInvalidContentFromSaveFailure()
    {
        string blockedPath = Path.Combine(_tempDir, "blocked-phrases.json");
        var store = new CommonPhraseStore(blockedPath);
        var vm = new RemoteBuddy.App.ViewModels.CommonPhrasesViewModel(store, () => null, () => { });
        string validJson = store.ExportJson();

        Assert.False(vm.TryImportJson("{ invalid"));
        Assert.Contains("检查 JSON", vm.StatusMessage);

        Directory.CreateDirectory(blockedPath);
        Assert.False(vm.TryImportJson(validJson));
        Assert.Contains("保存失败", vm.StatusMessage);
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public void RebuildLibrary_IndexesBindingsAcrossMaxEntries()
    {
        string path = Path.Combine(_tempDir, "indexed-phrases.json");
        var entries = Enumerable.Range(0, CommonPhraseStore.MaximumEntries)
            .Select(i => new CommonPhrase { Id = $"user-{i}", Label = $"词条{i}", Text = $"正文{i}" }).ToList();
        var archive = new CommonPhraseArchive
        {
            SchemaVersion = 2,
            Entries = entries,
            Bindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["ok"] = "user-499",
                ["up"] = "user-499",
                ["down"] = "user-499",
                ["left"] = "user-0"
            }
        };
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(archive));

        var store = new CommonPhraseStore(path);
        var vm = new RemoteBuddy.App.ViewModels.CommonPhrasesViewModel(store, () => RemoteModelType.GoogleG9N9N, () => { });

        Assert.Equal(CommonPhraseStore.MaximumEntries, vm.FilteredPhrases.Count);
        Assert.Equal(3, vm.FilteredPhrases.Single(p => p.Id == "user-499").AssignedBadges.Count);
        Assert.Single(vm.FilteredPhrases.Single(p => p.Id == "user-0").AssignedBadges);

        vm.SearchText = "词条499";
        Assert.Single(vm.FilteredPhrases);
        Assert.Equal(3, vm.FilteredPhrases[0].AssignedBadges.Count);
    }

    [Fact]
    public void RetryRead_IsolatesSubscriberExceptionAfterSuccessfulReload()
    {
        string path = Path.Combine(_tempDir, "retry-read-notify.json");
        var original = new CommonPhraseStore(path);
        original.SavePhrase(new CommonPhrase { Label = "恢复", Text = "重新读取成功" }, null);

        CommonPhraseStore store;
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            store = new CommonPhraseStore(path);
            Assert.True(store.IsReadBlocked);
        }

        int secondNotifications = 0;
        store.Changed += () => throw new InvalidOperationException("subscriber failure");
        store.Changed += () => secondNotifications++;

        Assert.True(store.RetryRead());

        Assert.False(store.IsReadBlocked);
        Assert.Equal(1, secondNotifications);
        Assert.Contains(store.Archive.Entries, e => e.Text == "重新读取成功");
    }

    [Fact]
    public void EditingAfterMalformedArchiveDeletedExternally_SavesWithoutThrowing()
    {
        string path = Path.Combine(_tempDir, "deleted-damaged-phrases.json");
        File.WriteAllText(path, "{ broken json");

        var store = new CommonPhraseStore(path);
        Assert.True(store.HasDamagedArchive);

        File.Delete(path);

        string id = store.SavePhrase(new CommonPhrase { Label = "新短语", Text = "正常保存" }, null);
        Assert.StartsWith("user-", id);
        Assert.Null(store.DamagedArchiveBackupPath);
        Assert.Contains(new CommonPhraseStore(path).Archive.Entries, p => p.Id == id && p.Text == "正常保存");
    }
}
