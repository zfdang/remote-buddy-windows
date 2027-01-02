// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using RemoteBuddy.Core.Diagnostics;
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
    Save,
    EmptySelection,
    Clipboard
}

public static class BackupErrorCodeExtensions
{
    public static string ToLogReason(this BackupErrorCode code) => code switch
    {
        BackupErrorCode.TooLarge => "too_large",
        BackupErrorCode.InvalidJson => "invalid",
        BackupErrorCode.UnsupportedVersion => "version",
        BackupErrorCode.WrongKind => "kind",
        BackupErrorCode.WrongPlatform => "platform",
        BackupErrorCode.WrongModel => "model",
        BackupErrorCode.LayoutMismatch => "layout",
        BackupErrorCode.InvalidContent => "invalid",
        BackupErrorCode.Capacity => "capacity_exceeded",
        BackupErrorCode.UnresolvedApp => "unresolved_app",
        BackupErrorCode.Stale => "stale",
        BackupErrorCode.Save => "save_failed",
        BackupErrorCode.EmptySelection => "empty_selection",
        BackupErrorCode.Clipboard => "clipboard_failed",
        _ => "invalid"
    };
}

public static class BackupDiagnostics
{
    public static string NewOperationId() => Guid.NewGuid().ToString("N")[..8];

    public static void Log(
        string operationId,
        BackupKind kind,
        string op,
        RemoteModelType? model,
        string phase,
        string result,
        int bytes = 0,
        int scopes = 0,
        int omitted = 0,
        string? reason = null,
        IReadOnlyList<string>? omittedDetails = null)
    {
        var sb = new StringBuilder();
        sb.Append("BACKUP operation_id=").Append(operationId)
          .Append(" kind=").Append(kind.ToWireValue())
          .Append(" op=").Append(op)
          .Append(" model=").Append(RemoteBackupModel.ToBackupModelId(model))
          .Append(" phase=").Append(phase)
          .Append(" result=").Append(result)
          .Append(" bytes=").Append(bytes)
          .Append(" scopes=").Append(scopes)
          .Append(" omitted=").Append(omitted);
        if (!string.IsNullOrWhiteSpace(reason))
        {
            sb.Append(" reason=").Append(reason);
        }
        if (omittedDetails is { Count: > 0 })
        {
            sb.Append(" omitted_details=[")
              .Append(string.Join(", ", omittedDetails.Take(16)))
              .Append(']');
            if (omittedDetails.Count > 16)
            {
                sb.Append($"(+{omittedDetails.Count - 16})");
            }
        }

        string line = sb.ToString();
        if (string.Equals(result, "ok", StringComparison.Ordinal) && omitted == 0)
        {
            AppLogger.Info(line, "SettingsBackup");
        }
        else
        {
            AppLogger.Warn(line, "SettingsBackup");
        }
    }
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
        BackupErrorCode.EmptySelection => AppLocalization.Get("Backup_Error_EmptySelection"),
        BackupErrorCode.Clipboard => AppLocalization.Get("Backup_Error_Clipboard"),
        _ => AppLocalization.Get("Backup_Error_InvalidContent")
    };
}

public static class SettingsBackupConstants
{
    public const int CurrentVersion = 1;
    public const int PhrasesVersion = CurrentVersion;
    public const int MappingsVersion = 2;
    public const int ByteLimit = 16 * 1024 * 1024;
    public const int ShareByteLimit = 60_000;
    public const string PlatformWindows = "Windows";
    public const string PlatformMacOS = "macOS";
    public const string ExportWebsite = CommonPhraseStore.ExportWebsite;
    public const string ExportGithub = CommonPhraseStore.ExportGithub;
    public const string DiscussionsNewUrl = "https://github.com/zfdang/remote-buddy/discussions/new";

    public static int VersionFor(BackupKind kind) =>
        kind == BackupKind.Mappings ? MappingsVersion : PhrasesVersion;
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
        RemoteModelType.OnnVoiceRemote => "onn_voice_remote",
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
        RemoteModelType.OnnVoiceRemote => "Onn-Voice-Remote",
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
            case "onn_voice_remote":
                model = RemoteModelType.OnnVoiceRemote;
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
        if (targetModel is null or RemoteModelType.Unknown) return false;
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

    public static string DisplayNameForV1Key(string v1Key) =>
        TryFromV1Key(v1Key, out var button) ? RemoteButtonMetadata.GetDisplayName(button) : v1Key;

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
        RemoteModelType.OnnVoiceRemote => RemoteCatalog.Get(modelType).MappingCanvas.ButtonPlacements.Select(p => p.Button).ToArray(),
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

/// <summary>
/// Matches macOS <c>CommonPhrase</c> wire representation in v1 phrase backups (<c>id</c> is 1-based string ID).
/// </summary>
public sealed class PhraseBackupEntry
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;

    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;
}

public sealed class PhraseBackupPayload
{
    [JsonPropertyName("entries")]
    public List<PhraseBackupEntry> Entries { get; set; } = [];

    /// <summary>
    /// Maps canonical v1 button keys (e.g. <c>"ok"</c>, <c>"star"</c>) to entry <see cref="PhraseBackupEntry.Id"/>
    /// (1-based string IDs such as <c>"1"</c>, <c>"2"</c>) for full cross-platform compatibility with macOS.
    /// </summary>
    [JsonPropertyName("bindings")]
    public Dictionary<string, string> Bindings { get; set; } = new(StringComparer.Ordinal);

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

public sealed record PhraseBindingChange(
    string V1Key,
    string ButtonName,
    string OldLabel,
    string NewLabel)
{
    public string SummaryLine => $"{ButtonName}: {OldLabel} → {NewLabel}";
}

public sealed class PhraseMerge
{
    public CommonPhraseArchive Draft { get; init; } = new();
    public int TotalIncoming { get; init; }
    public int Added { get; init; }
    public int Reused { get; init; }
    public IReadOnlyList<string> ChangedKeys { get; init; } = [];
    public IReadOnlyList<PhraseBindingChange> BindingChanges { get; init; } = [];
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

    public static byte[] EncodePhrases(CommonPhraseArchive archive, RemoteModelType? model, string? operationId = null)
    {
        ArgumentNullException.ThrowIfNull(archive);
        string opId = operationId ?? BackupDiagnostics.NewOperationId();
        if (model is null or RemoteModelType.Unknown)
        {
            BackupDiagnostics.Log(opId, BackupKind.Phrases, "export", model, "encode", "failed", reason: BackupErrorCode.LayoutMismatch.ToLogReason());
            throw new BackupErrorException(BackupErrorCode.LayoutMismatch);
        }

        var layout = BackupButtonKeys.GetPhraseLayout(model);
        var entriesById = archive.Entries.ToDictionary(e => e.Id, StringComparer.Ordinal);

        var exportedEntries = new List<PhraseBackupEntry>(archive.Entries.Count);
        var exportIdByLocalId = new Dictionary<string, string>(StringComparer.Ordinal);

        for (int i = 0; i < archive.Entries.Count; i++)
        {
            var entry = archive.Entries[i];
            string exportId = (i + 1).ToString();
            exportIdByLocalId[entry.Id] = exportId;
            exportedEntries.Add(new PhraseBackupEntry
            {
                Id = exportId,
                Label = entry.Label,
                Text = entry.Text
            });
        }

        var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
        var unassigned = new List<string>();
        foreach (string v1Key in layout)
        {
            string internalKey = RemoteButtonMetadata.NormalizePhraseKey(v1Key);
            if (archive.Bindings.TryGetValue(internalKey, out string? phraseId) &&
                entriesById.ContainsKey(phraseId) &&
                exportIdByLocalId.TryGetValue(phraseId, out string? exportId))
            {
                bindings[v1Key] = exportId;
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

        byte[] data = SerializeEnvelope(envelope);
        if (data.Length > SettingsBackupConstants.ByteLimit)
        {
            BackupDiagnostics.Log(opId, BackupKind.Phrases, "export", model, "encode", "failed", bytes: data.Length, reason: BackupErrorCode.TooLarge.ToLogReason());
            throw new BackupErrorException(BackupErrorCode.TooLarge);
        }

        BackupDiagnostics.Log(opId, BackupKind.Phrases, "export", model, "encode", "ok", bytes: data.Length);

        return data;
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
        if (targetModel is null or RemoteModelType.Unknown)
        {
            throw new BackupErrorException(BackupErrorCode.LayoutMismatch);
        }

        SettingsBackupEnvelope envelope;
        try
        {
            using var doc = JsonDocument.Parse(data);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new BackupErrorException(BackupErrorCode.InvalidJson);
            }

            // Check header fields before full deserialization so future schemas or cross-platform
            // payloads report specific errors instead of generic InvalidJson.
            // Kind is checked before version because each backup kind carries its own version.
            if (TryReadStringProperty(doc.RootElement, "kind", out string? rawKind))
            {
                if (!BackupKindExtensions.TryParseWireValue(rawKind, out var headerKind) ||
                    headerKind != expectedKind)
                {
                    throw new BackupErrorException(BackupErrorCode.WrongKind);
                }
            }

            if (TryReadVersion(doc.RootElement, out int parsedVersion) &&
                parsedVersion != SettingsBackupConstants.VersionFor(expectedKind))
            {
                throw new BackupErrorException(BackupErrorCode.UnsupportedVersion, version: parsedVersion);
            }

            if (TryReadStringProperty(doc.RootElement, "platform", out string? rawPlatform))
            {
                bool headerPlatformOk = expectedKind == BackupKind.Phrases
                    ? string.Equals(rawPlatform, SettingsBackupConstants.PlatformWindows, StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(rawPlatform, SettingsBackupConstants.PlatformMacOS, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(rawPlatform, SettingsBackupConstants.PlatformWindows, StringComparison.OrdinalIgnoreCase);
                if (!headerPlatformOk)
                {
                    throw new BackupErrorException(BackupErrorCode.WrongPlatform, actualPlatform: rawPlatform);
                }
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

        if (envelope.Version != SettingsBackupConstants.VersionFor(expectedKind))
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
            : BackupButtonKeys.GetMappingLayout(targetModel.Value);

        if (envelope.Layout == null ||
            envelope.Layout.Count != expectedLayout.Count ||
            !envelope.Layout.OrderBy(k => k, StringComparer.Ordinal).SequenceEqual(expectedLayout, StringComparer.Ordinal))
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

        // Validate every incoming phrase entry and ensure unique non-empty IDs.
        var seenIncomingIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in payload.Entries)
        {
            if (entry == null ||
                string.IsNullOrWhiteSpace(entry.Id) ||
                entry.Id.Length > CommonPhrase.MaximumIdLength ||
                !seenIncomingIds.Add(entry.Id) ||
                string.IsNullOrWhiteSpace(entry.Label) ||
                string.IsNullOrWhiteSpace(entry.Text) ||
                entry.Label.Trim().Length > CommonPhrase.MaximumLabelLength ||
                entry.Text.Length > CommonPhrase.MaximumTextLength)
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }
        }

        // Validate bindings and unassigned sets against layout and entry IDs.
        var unassignedSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (string key in payload.Unassigned)
        {
            if (!layoutSet.Contains(key) || !unassignedSet.Add(key))
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }
        }

        foreach (var (key, entryId) in payload.Bindings)
        {
            if (!layoutSet.Contains(key) ||
                unassignedSet.Contains(key) ||
                string.IsNullOrWhiteSpace(entryId) ||
                !seenIncomingIds.Contains(entryId))
            {
                throw new BackupErrorException(BackupErrorCode.InvalidContent);
            }
        }

        // Merge entries by exact Text match (whitespace-preserving). Never trust foreign IDs.
        var draftEntries = current.Entries.Select(e => e.Clone()).ToList();
        var idByExactText = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var existing in draftEntries)
        {
            idByExactText.TryAdd(existing.Text, existing.Id);
        }

        var localIdByIncomingId = new Dictionary<string, string>(StringComparer.Ordinal);
        int added = 0;
        int reused = 0;

        foreach (var incoming in payload.Entries)
        {
            if (idByExactText.TryGetValue(incoming.Text, out string? existingId))
            {
                localIdByIncomingId[incoming.Id] = existingId;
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
                localIdByIncomingId[incoming.Id] = newId;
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
        var bindingChanges = new List<PhraseBindingChange>();
        string unassignedText = AppLocalization.Get("CommonPhrases_Unassigned");

        foreach (string v1Key in layoutSet.OrderBy(k => k, StringComparer.Ordinal))
        {
            string internalKey = RemoteButtonMetadata.NormalizePhraseKey(v1Key);
            CommonPhrase? oldEntry = current.Bindings.TryGetValue(internalKey, out string? oldId) &&
                                     currentEntriesById.TryGetValue(oldId, out var oe)
                ? oe
                : null;

            if (payload.Bindings.TryGetValue(v1Key, out string? incomingEntryId))
            {
                string targetId = localIdByIncomingId[incomingEntryId];
                draftBindings[internalKey] = targetId;
                CommonPhrase? newEntry = draftEntriesById.TryGetValue(targetId, out var ne) ? ne : null;
                if (!string.Equals(oldEntry?.Text, newEntry?.Text, StringComparison.Ordinal))
                {
                    string oldDisplay = oldEntry?.Label ?? unassignedText;
                    string newDisplay = newEntry?.Label ?? unassignedText;
                    if (oldEntry != null && newEntry != null &&
                        string.Equals(oldEntry.Label, newEntry.Label, StringComparison.Ordinal))
                    {
                        oldDisplay = FormatPhraseTextPreview(oldEntry.Text);
                        newDisplay = FormatPhraseTextPreview(newEntry.Text);
                    }
                    changedKeys.Add(v1Key);
                    bindingChanges.Add(new PhraseBindingChange(
                        v1Key,
                        BackupButtonKeys.DisplayNameForV1Key(v1Key),
                        oldDisplay,
                        newDisplay));
                }
            }
            else if (unassignedSet.Contains(v1Key))
            {
                draftBindings.Remove(internalKey);
                if (oldEntry != null)
                {
                    changedKeys.Add(v1Key);
                    bindingChanges.Add(new PhraseBindingChange(
                        v1Key,
                        BackupButtonKeys.DisplayNameForV1Key(v1Key),
                        oldEntry.Label,
                        unassignedText));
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
            TotalIncoming = payload.Entries.Count,
            Added = added,
            Reused = reused,
            ChangedKeys = changedKeys,
            BindingChanges = bindingChanges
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

    private static bool TryReadStringProperty(JsonElement root, string name, out string? value)
    {
        value = null;
        foreach (var prop in root.EnumerateObject())
        {
            if (!string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            if (prop.Value.ValueKind == JsonValueKind.String)
            {
                value = prop.Value.GetString();
                return true;
            }
            return false;
        }
        return false;
    }

    private static string FormatPhraseTextPreview(string text)
    {
        string singleLine = text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
        return singleLine.Length > 24 ? singleLine[..23] + "…" : singleLine;
    }
}
