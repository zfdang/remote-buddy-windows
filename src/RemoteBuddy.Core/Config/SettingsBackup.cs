// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;

namespace RemoteBuddy.Core.Config;

public enum BackupKind
{
    Phrases,
    Mappings
}

public enum BackupErrorCode
{
    TooLarge,
    InvalidJson,
    UnsupportedVersion,
    WrongKind,
    WrongPlatform,
    WrongModel,
    LayoutMismatch,
    InvalidContent,
    Capacity,
    UnresolvedApp,
    Stale,
    Save
}

public sealed class BackupErrorException : Exception
{
    public BackupErrorCode Code { get; }
    public int? Version { get; }
    public string? ActualPlatform { get; }
    public string? ActualModel { get; }
    public int? Excess { get; }
    public string? AppName { get; }

    public BackupErrorException(
        BackupErrorCode code,
        int? version = null,
        string? actualPlatform = null,
        string? actualModel = null,
        int? excess = null,
        string? appName = null,
        Exception? innerException = null)
        : base(FormatMessage(code, version, actualPlatform, actualModel, excess, appName), innerException)
    {
        Code = code;
        Version = version;
        ActualPlatform = actualPlatform;
        ActualModel = actualModel;
        Excess = excess;
        AppName = appName;
    }

    public static string FormatMessage(
        BackupErrorCode code,
        int? version = null,
        string? actualPlatform = null,
        string? actualModel = null,
        int? excess = null,
        string? appName = null) => code switch
    {
        BackupErrorCode.TooLarge => AppLocalization.Get("Backup_Error_TooLarge"),
        BackupErrorCode.InvalidJson => AppLocalization.Get("Backup_Error_InvalidJson"),
        BackupErrorCode.UnsupportedVersion => AppLocalization.Format("Backup_Error_UnsupportedVersion", version ?? 0),
        BackupErrorCode.WrongKind => AppLocalization.Get("Backup_Error_WrongKind"),
        BackupErrorCode.WrongPlatform => AppLocalization.Format("Backup_Error_WrongPlatform", actualPlatform ?? string.Empty),
        BackupErrorCode.WrongModel => AppLocalization.Format("Backup_Error_WrongModel", actualModel ?? string.Empty),
        BackupErrorCode.LayoutMismatch => AppLocalization.Get("Backup_Error_LayoutMismatch"),
        BackupErrorCode.InvalidContent => AppLocalization.Get("Backup_Error_InvalidContent"),
        BackupErrorCode.Capacity => AppLocalization.Format("Backup_Error_Capacity", CommonPhraseStore.MaximumEntries, excess ?? 0),
        BackupErrorCode.UnresolvedApp => AppLocalization.Format("Backup_Error_UnresolvedApp", appName ?? string.Empty),
        BackupErrorCode.Stale => AppLocalization.Get("Backup_Error_Stale"),
        BackupErrorCode.Save => AppLocalization.Get("Backup_Error_Save"),
        _ => AppLocalization.Get("Backup_Error_InvalidContent")
    };
}

public static class SettingsBackupConstants
{
    public const int CurrentVersion = 1;
    public const int ByteLimit = 16 * 1024 * 1024;
    public const int ShareByteLimit = 60_000;
    public const string PlatformWindows = "Windows";
    public const string PlatformMacOS = "macOS";
    public const string ExportWebsite = CommonPhraseStore.ExportWebsite;
    public const string ExportGithub = CommonPhraseStore.ExportGithub;
    public const string DiscussionsNewUrl = "https://github.com/zfdang/remote-buddy/discussions/new";
}

public static class BackupKindExtensions
{
    public static string ToWireValue(this BackupKind kind) => kind switch
    {
        BackupKind.Phrases => "phrases",
        BackupKind.Mappings => "mappings",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public static bool TryParseWireValue(string? value, out BackupKind kind)
    {
        if (string.Equals(value, "phrases", StringComparison.Ordinal))
        {
            kind = BackupKind.Phrases;
            return true;
        }
        if (string.Equals(value, "mappings", StringComparison.Ordinal))
        {
            kind = BackupKind.Mappings;
            return true;
        }
        kind = default;
        return false;
    }

    public static string FileStem(this BackupKind kind) => kind switch
    {
        BackupKind.Phrases => "remote-buddy-phrases",
        BackupKind.Mappings => "remote-buddy-mappings",
        _ => "remote-buddy-backup"
    };

    public static string DiscussionCategory(this BackupKind kind) => kind switch
    {
        BackupKind.Phrases => "常用语分享",
        BackupKind.Mappings => "按键映射-windows",
        _ => "常用语分享"
    };

    public static string DefaultTopic(this BackupKind kind) => kind switch
    {
        BackupKind.Phrases => AppLocalization.Get("Backup_Topic_Phrases"),
        BackupKind.Mappings => AppLocalization.Get("Backup_Topic_Mappings"),
        _ => AppLocalization.Get("Backup_Topic_Phrases")
    };
}

public static class RemoteBackupModel
{
    public static string ToBackupModelId(RemoteModelType? model) => (model ?? RemoteModelType.XiaomiRC001) switch
    {
        RemoteModelType.XiaomiRC001 or RemoteModelType.Unknown => "rc001",
        RemoteModelType.XiaomiRC003 => "rc003",
        RemoteModelType.GoogleG9N9N => "chromecast_voice_remote",
        RemoteModelType.GoogleZTKAIR57 => "google_ztk_air57",
        RemoteModelType.GoogleGY3LE => "google_streamer_voice_remote",
        RemoteModelType.G10SProBT => "g10s_pro_bt",
        RemoteModelType.T1Remote => "t1_remote",
        _ => "rc001"
    };

    public static string ToBackupShortName(RemoteModelType? model) => (model ?? RemoteModelType.XiaomiRC001) switch
    {
        RemoteModelType.XiaomiRC001 or RemoteModelType.Unknown => "RC001",
        RemoteModelType.XiaomiRC003 => "RC003",
        RemoteModelType.GoogleG9N9N => "G9N9N",
        RemoteModelType.GoogleZTKAIR57 => "ZTKA-IR57",
        RemoteModelType.GoogleGY3LE => "GY3LE",
        RemoteModelType.G10SProBT => "G10S-Pro-BT",
        RemoteModelType.T1Remote => "T1",
        _ => "RC001"
    };

    public static bool TryFromBackupModelId(string? modelId, out RemoteModelType model)
    {
        switch (modelId?.Trim().ToLowerInvariant())
        {
            case "rc001":
                model = RemoteModelType.XiaomiRC001;
                return true;
            case "rc003":
                model = RemoteModelType.XiaomiRC003;
                return true;
            case "chromecast_voice_remote":
                model = RemoteModelType.GoogleG9N9N;
                return true;
            case "google_ztk_air57":
                model = RemoteModelType.GoogleZTKAIR57;
                return true;
            case "google_streamer_voice_remote":
                model = RemoteModelType.GoogleGY3LE;
                return true;
            case "g10s_pro_bt":
                model = RemoteModelType.G10SProBT;
                return true;
            case "t1_remote":
                model = RemoteModelType.T1Remote;
                return true;
            default:
                model = RemoteModelType.Unknown;
                return false;
        }
    }

    public static string DisplayModelName(string? modelId)
    {
        if (TryFromBackupModelId(modelId, out var parsed))
        {
            return RemoteCatalog.Get(parsed).GetDisplayName();
        }
        return string.IsNullOrWhiteSpace(modelId) ? "?" : modelId.Trim();
    }

    public static bool AreCompatible(string? incomingModelId, RemoteModelType? targetModel)
    {
        if (string.IsNullOrWhiteSpace(incomingModelId)) return false;
        string incoming = incomingModelId.Trim().ToLowerInvariant();
        string target = ToBackupModelId(targetModel);
        if (string.Equals(incoming, target, StringComparison.Ordinal)) return true;

        if (incoming is "rc001" or "rc003" && target is "rc001" or "rc003") return true;
        if (incoming is "chromecast_voice_remote" or "google_ztk_air57" &&
            target is "chromecast_voice_remote" or "google_ztk_air57")
        {
            return true;
        }
        return false;
    }
}

public static class BackupButtonKeys
{
    /// <summary>
    /// Converts a <see cref="RemoteButton"/> to its canonical v1 exchange key.
    /// Aligns <see cref="RemoteButton.Custom"/> to <c>"star"</c> for cross-platform
    /// compatibility with macOS.
    /// </summary>
    public static string? ToV1Key(RemoteButton button) => button switch
    {
        RemoteButton.Custom => "star",
        RemoteButton.Back => "back",
        _ => RemoteButtonMetadata.TryGetPhraseKey(button)
    };

    public static bool TryFromV1Key(string? key, out RemoteButton button)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            button = RemoteButton.None;
            return false;
        }

        string trimmed = key.Trim();
        if (string.Equals(trimmed, "back", StringComparison.OrdinalIgnoreCase))
        {
            button = RemoteButton.Back;
            return true;
        }

        if (string.Equals(trimmed, "star", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "custom", StringComparison.OrdinalIgnoreCase))
        {
            button = RemoteButton.Custom;
            return true;
        }

        return RemoteButtonMetadata.TryFromPhraseKey(trimmed, out button);
    }

    public static IReadOnlyList<string> GetPhraseLayout(RemoteModelType? model) =>
        CommonPhraseStore.GetButtons(model)
            .Select(ToV1Key)
            .Where(k => !string.IsNullOrEmpty(k))
            .Select(k => k!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();

    public static IReadOnlyList<RemoteButton> GetMappingButtons(RemoteModelType modelType) => modelType switch
    {
        RemoteModelType.XiaomiRC001 or RemoteModelType.XiaomiRC003 or RemoteModelType.Unknown =>
            [
                RemoteButton.Power, RemoteButton.Up, RemoteButton.Left, RemoteButton.Ok, RemoteButton.Right, RemoteButton.Down,
                RemoteButton.Back, RemoteButton.Home, RemoteButton.Menu, RemoteButton.VolumeUp, RemoteButton.VolumeDown, RemoteButton.LiveTv
            ],
        RemoteModelType.GoogleG9N9N or RemoteModelType.GoogleZTKAIR57 =>
            [
                RemoteButton.Power, RemoteButton.Up, RemoteButton.Left, RemoteButton.Ok, RemoteButton.Right, RemoteButton.Down,
                RemoteButton.Back, RemoteButton.Home, RemoteButton.VolumeUp, RemoteButton.VolumeDown, RemoteButton.Mute,
                RemoteButton.YouTube, RemoteButton.Netflix, RemoteButton.Input
            ],
        RemoteModelType.GoogleGY3LE =>
            [
                RemoteButton.Power, RemoteButton.Up, RemoteButton.Left, RemoteButton.Ok, RemoteButton.Right, RemoteButton.Down,
                RemoteButton.Back, RemoteButton.Home, RemoteButton.VolumeUp, RemoteButton.VolumeDown, RemoteButton.Mute,
                RemoteButton.YouTube, RemoteButton.Netflix, RemoteButton.Custom
            ],
        RemoteModelType.T1Remote =>
            [
                RemoteButton.Power, RemoteButton.Back, RemoteButton.Home, RemoteButton.Menu,
                RemoteButton.VolumeUp, RemoteButton.VolumeDown, RemoteButton.Mute
            ],
        RemoteModelType.G10SProBT =>
            [
                RemoteButton.Power, RemoteButton.PlayPause,
                RemoteButton.Up, RemoteButton.Left, RemoteButton.Ok, RemoteButton.Right, RemoteButton.Down,
                RemoteButton.Back, RemoteButton.Home, RemoteButton.Menu,
                RemoteButton.PageUp, RemoteButton.PageDown,
                RemoteButton.VolumeUp, RemoteButton.VolumeDown, RemoteButton.Delete, RemoteButton.Mute
            ],
        _ => []
    };

    public static IReadOnlyList<string> GetMappingLayout(RemoteModelType modelType) =>
        GetMappingButtons(modelType)
            .Select(ToV1Key)
            .Where(k => !string.IsNullOrEmpty(k))
            .Select(k => k!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();
}

public sealed class PhraseBackupEntry
{
    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;
}

public sealed class PhraseBackupPayload
{
    [JsonPropertyName("entries")]
    public List<PhraseBackupEntry> Entries { get; set; } = [];

    [JsonPropertyName("bindings")]
    public Dictionary<string, int> Bindings { get; set; } = new(StringComparer.Ordinal);

    [JsonPropertyName("unassigned")]
    public List<string> Unassigned { get; set; } = [];
}

public sealed class SettingsBackupEnvelope
{
    [JsonPropertyName("version")]
    public int Version { get; set; } = SettingsBackupConstants.CurrentVersion;

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = string.Empty;

    [JsonPropertyName("platform")]
    public string Platform { get; set; } = SettingsBackupConstants.PlatformWindows;

    [JsonPropertyName("model")]
    public string Model { get; set; } = string.Empty;

    [JsonPropertyName("layout")]
    public List<string> Layout { get; set; } = [];

    [JsonPropertyName("phrases")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PhraseBackupPayload? Phrases { get; set; }

    [JsonPropertyName("scopes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<MappingScopeBackup>? Scopes { get; set; }

    [JsonPropertyName("website")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Website { get; set; }

    [JsonPropertyName("github")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Github { get; set; }
}

public sealed class PhraseMerge
{
    public CommonPhraseArchive Draft { get; init; } = new();
    public int Added { get; init; }
    public int Reused { get; init; }
    public IReadOnlyList<string> ChangedKeys { get; init; } = [];
}

public static class SettingsBackupCodec
{
    internal static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static byte[] EncodePhrases(CommonPhraseArchive archive, RemoteModelType? model)
    {
        ArgumentNullException.ThrowIfNull(archive);
        var layout = BackupButtonKeys.GetPhraseLayout(model);
        var entriesById = archive.Entries.ToDictionary(e => e.Id, StringComparer.Ordinal);

        var exportedEntries = new List<PhraseBackupEntry>();
        var entryIndexById = new Dictionary<string, int>(StringComparer.Ordinal);

        // Preserve library order for entries referenced by this layout, then any remaining entries?
        // Match macOS PR #557: export all entries in archive order, and bind layout keys to their indices.
        for (int i = 0; i < archive.Entries.Count; i++)
        {
            var entry = archive.Entries[i];
            entryIndexById[entry.Id] = i;
            exportedEntries.Add(new PhraseBackupEntry
            {
                Label = entry.Label,
                Text = entry.Text
            });
        }

        var bindings = new Dictionary<string, int>(StringComparer.Ordinal);
        var unassigned = new List<string>();
        foreach (string v1Key in layout)
        {
            string internalKey = RemoteButtonMetadata.NormalizePhraseKey(v1Key);
            if (archive.Bindings.TryGetValue(internalKey, out string? phraseId) &&
                entriesById.ContainsKey(phraseId) &&
                entryIndexById.TryGetValue(phraseId, out int index))
            {
                bindings[v1Key] = index;
            }
            else
            {
                unassigned.Add(v1Key);
            }
        }

        var envelope = new SettingsBackupEnvelope
        {
            Version = SettingsBackupConstants.CurrentVersion,
            Kind = BackupKind.Phrases.ToWireValue(),
            Platform = SettingsBackupConstants.PlatformWindows,
            Model = RemoteBackupModel.ToBackupModelId(model),
            Layout = layout.ToList(),
            Phrases = new PhraseBackupPayload
            {
                Entries = exportedEntries,
                Bindings = bindings,
                Unassigned = unassigned
            },
            Website = SettingsBackupConstants.ExportWebsite,
            Github = SettingsBackupConstants.ExportGithub
        };

        return SerializeEnvelope(envelope);
    }

    internal static byte[] SerializeEnvelope(SettingsBackupEnvelope envelope)
    {
        string json = JsonSerializer.Serialize(envelope, SerializerOptions);
        return Encoding.UTF8.GetBytes(json);
    }

    public static byte[] PastedData(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            throw new BackupErrorException(BackupErrorCode.InvalidJson);
        }

        int byteCount = Encoding.UTF8.GetByteCount(rawText);
        if (byteCount > SettingsBackupConstants.ByteLimit + 1024)
        {
            throw new BackupErrorException(BackupErrorCode.TooLarge);
        }

        string text = rawText.Trim();

        // Strip one or more leading HTML comments (e.g. GitHub Discussion template hints).
        while (text.StartsWith("<!--", StringComparison.Ordinal))
        {
            int end = text.IndexOf("-->", 4, StringComparison.Ordinal);
            if (end < 0) break;
            text = text[(end + 3)..].TrimStart();
        }

        // Unwrap optional fenced code block (``` or ```json).
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            int firstNewline = text.IndexOf('\n');
            if (firstNewline >= 0)
            {
                string openingFence = text[..firstNewline].Trim();
                if (openingFence is "```" or "```json" or "```JSON")
                {
                    int closingFence = text.LastIndexOf("```", StringComparison.Ordinal);
                    if (closingFence > firstNewline)
                    {
                        text = text[(firstNewline + 1)..closingFence].Trim();
                    }
                }
            }
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new BackupErrorException(BackupErrorCode.InvalidJson);
        }

        byte[] data = Encoding.UTF8.GetBytes(text);
        if (data.Length > SettingsBackupConstants.ByteLimit)
        {
            throw new BackupErrorException(BackupErrorCode.TooLarge);
        }

        return data;
    }

    public static SettingsBackupEnvelope Decode(byte[] data, BackupKind expectedKind, RemoteModelType? targetModel)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length > SettingsBackupConstants.ByteLimit)
        {
            throw new BackupErrorException(BackupErrorCode.TooLarge);
        }
        if (data.Length == 0)
        {
            throw new BackupErrorException(BackupErrorCode.InvalidJson);
        }

        SettingsBackupEnvelope envelope;
        try
        {
            using var doc = JsonDocument.Parse(data);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new BackupErrorException(BackupErrorCode.InvalidJson);
            }

            // Check version before full deserialization so future schemas report UnsupportedVersion cleanly.
            if (TryReadVersion(doc.RootElement, out int parsedVersion) &&
                parsedVersion != SettingsBackupConstants.CurrentVersion)
            {
                throw new BackupErrorException(BackupErrorCode.UnsupportedVersion, version: parsedVersion);
            }

            envelope = JsonSerializer.Deserialize<SettingsBackupEnvelope>(data, SerializerOptions)
                ?? throw new BackupErrorException(BackupErrorCode.InvalidJson);
        }
        catch (BackupErrorException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new BackupErrorException(BackupErrorCode.InvalidJson, innerException: ex);
        }

        if (envelope.Version != SettingsBackupConstants.CurrentVersion)
        {
            throw new BackupErrorException(BackupErrorCode.UnsupportedVersion, version: envelope.Version);
        }

        if (!BackupKindExtensions.TryParseWireValue(envelope.Kind, out var actualKind) ||
            actualKind != expectedKind)
        {
            throw new BackupErrorException(BackupErrorCode.WrongKind);
        }

        bool platformOk = expectedKind == BackupKind.Phrases
            ? string.Equals(envelope.Platform, SettingsBackupConstants.PlatformWindows, StringComparison.OrdinalIgnoreCase) ||
              string.Equals(envelope.Platform, SettingsBackupConstants.PlatformMacOS, StringComparison.OrdinalIgnoreCase)
            : string.Equals(envelope.Platform, SettingsBackupConstants.PlatformWindows, StringComparison.OrdinalIgnoreCase);

        if (!platformOk)
        {
            throw new BackupErrorException(BackupErrorCode.WrongPlatform, actualPlatform: envelope.Platform);
        }

        if (!RemoteBackupModel.AreCompatible(envelope.Model, targetModel))
        {
            throw new BackupErrorException(
                BackupErrorCode.WrongModel,
                actualModel: RemoteBackupModel.DisplayModelName(envelope.Model));
        }

        var expectedLayout = expectedKind == BackupKind.Phrases
            ? BackupButtonKeys.GetPhraseLayout(targetModel)
            : BackupButtonKeys.GetMappingLayout(targetModel ?? RemoteModelType.XiaomiRC001);

        if (envelope.Layout == null ||
            envelope.Layout.Count != expectedLayout.Count ||
            !envelope.Layout.SequenceEqual(expectedLayout, StringComparer.Ordinal))
        {
            throw new BackupErrorException(BackupErrorCode.LayoutMismatch);
        }

        if (expectedKind == BackupKind.Phrases)
        {
            if (envelope.Phrases == null || envelope.Scopes != null)
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }
        }
        else
        {
            if (envelope.Scopes == null || envelope.Phrases != null)
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }
        }

        return envelope;
    }

    public static PhraseMerge PlanPhraseMerge(
        CommonPhraseArchive current,
        SettingsBackupEnvelope backup,
        RemoteModelType? targetModel)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(backup);

        if (backup.Phrases is not { } payload)
        {
            throw new BackupErrorException(BackupErrorCode.InvalidContent);
        }

        var layoutSet = new HashSet<string>(BackupButtonKeys.GetPhraseLayout(targetModel), StringComparer.Ordinal);
        if (payload.Entries == null || payload.Bindings == null || payload.Unassigned == null)
        {
            throw new BackupErrorException(BackupErrorCode.InvalidContent);
        }

        // Validate every incoming phrase entry.
        foreach (var entry in payload.Entries)
        {
            if (entry == null ||
                string.IsNullOrWhiteSpace(entry.Label) ||
                string.IsNullOrWhiteSpace(entry.Text) ||
                entry.Label.Trim().Length > CommonPhrase.MaximumLabelLength ||
                entry.Text.Length > CommonPhrase.MaximumTextLength)
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }
        }

        // Validate bindings and unassigned sets against layout.
        var unassignedSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (string key in payload.Unassigned)
        {
            if (!layoutSet.Contains(key) || !unassignedSet.Add(key))
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }
        }

        foreach (var (key, index) in payload.Bindings)
        {
            if (!layoutSet.Contains(key) ||
                unassignedSet.Contains(key) ||
                index < 0 ||
                index >= payload.Entries.Count)
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }
        }

        // Merge entries by exact Text match (whitespace-preserving).
        var draftEntries = current.Entries.Select(e => e.Clone()).ToList();
        var idByExactText = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var existing in draftEntries)
        {
            idByExactText.TryAdd(existing.Text, existing.Id);
        }

        var indexToLocalId = new string[payload.Entries.Count];
        int added = 0;
        int reused = 0;

        for (int i = 0; i < payload.Entries.Count; i++)
        {
            var incoming = payload.Entries[i];
            if (idByExactText.TryGetValue(incoming.Text, out string? existingId))
            {
                indexToLocalId[i] = existingId;
                reused++;
            }
            else
            {
                string newId = "user-" + Guid.NewGuid().ToString("N");
                var created = new CommonPhrase
                {
                    Id = newId,
                    Label = incoming.Label.Trim(),
                    Text = incoming.Text
                };
                if (!created.IsValid)
                {
                    throw new BackupErrorException(BackupErrorCode.InvalidContent);
                }
                draftEntries.Add(created);
                idByExactText[incoming.Text] = newId;
                indexToLocalId[i] = newId;
                added++;
            }
        }

        if (draftEntries.Count > CommonPhraseStore.MaximumEntries)
        {
            throw new BackupErrorException(
                BackupErrorCode.Capacity,
                excess: draftEntries.Count - CommonPhraseStore.MaximumEntries);
        }

        var draftBindings = new Dictionary<string, string>(current.Bindings, StringComparer.OrdinalIgnoreCase);
        var currentEntriesById = current.Entries.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var draftEntriesById = draftEntries.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var changedKeys = new List<string>();

        foreach (string v1Key in layoutSet.OrderBy(k => k, StringComparer.Ordinal))
        {
            string internalKey = RemoteButtonMetadata.NormalizePhraseKey(v1Key);
            string? oldText = current.Bindings.TryGetValue(internalKey, out string? oldId) &&
                              currentEntriesById.TryGetValue(oldId, out var oldEntry)
                ? oldEntry.Text
                : null;

            if (payload.Bindings.TryGetValue(v1Key, out int entryIndex))
            {
                string targetId = indexToLocalId[entryIndex];
                draftBindings[internalKey] = targetId;
                string? newText = draftEntriesById.TryGetValue(targetId, out var newEntry)
                    ? newEntry.Text
                    : null;
                if (!string.Equals(oldText, newText, StringComparison.Ordinal))
                {
                    changedKeys.Add(v1Key);
                }
            }
            else if (unassignedSet.Contains(v1Key))
            {
                draftBindings.Remove(internalKey);
                if (oldText != null)
                {
                    changedKeys.Add(v1Key);
                }
            }
        }

        var draft = new CommonPhraseArchive
        {
            SchemaVersion = 2,
            Entries = draftEntries,
            Bindings = draftBindings,
            BuiltInIDs = current.BuiltInIDs?.ToList(),
            BuiltInBindingKeys = current.BuiltInBindingKeys?.ToList()
        };

        return new PhraseMerge
        {
            Draft = draft,
            Added = added,
            Reused = reused,
            ChangedKeys = changedKeys
        };
    }

    public static string BuildDefaultFileName(BackupKind kind, RemoteModelType? model, DateTime? now = null)
    {
        DateTime timestamp = now ?? DateTime.Now;
        return $"{kind.FileStem()}-{RemoteBackupModel.ToBackupModelId(model)}-{timestamp:yyyyMMdd}.json";
    }

    public static string BuildShareUrl(BackupKind kind, RemoteModelType? model, string? topic, string pasteHint)
    {
        string normalizedTopic = string.IsNullOrWhiteSpace(topic)
            ? kind.DefaultTopic()
            : topic.Trim();

        string rawTitle = $"[{SettingsBackupConstants.PlatformWindows}] [{RemoteBackupModel.ToBackupShortName(model)}] {normalizedTopic}";
        string title = rawTitle.Length > 150 ? rawTitle[..149] + "…" : rawTitle;
        string body = $"<!-- {pasteHint} -->\n```json\n\n```";

        string category = kind.DiscussionCategory();
        return $"{SettingsBackupConstants.DiscussionsNewUrl}" +
               $"?category={Uri.EscapeDataString(category)}" +
               $"&title={Uri.EscapeDataString(title)}" +
               $"&body={Uri.EscapeDataString(body)}";
    }

    private static bool TryReadVersion(JsonElement root, out int version)
    {
        version = 0;
        foreach (var prop in root.EnumerateObject())
        {
            if (!string.Equals(prop.Name, "version", StringComparison.OrdinalIgnoreCase)) continue;
            if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetInt32(out version))
            {
                return true;
            }
            return false;
        }
        return false;
    }
}
