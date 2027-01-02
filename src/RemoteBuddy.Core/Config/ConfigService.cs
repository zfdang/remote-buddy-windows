// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.Json;
using System.Text.Json.Serialization;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Integrations;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.Core.Config;

public class ConfigService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters =
        {
            new TolerantRemoteModelTypeConverter(),
            new TolerantRemoteButtonConverter(),
            new JsonStringEnumConverter()
        }
    };

    private sealed class TolerantRemoteModelTypeConverter : JsonConverter<RemoteModelType>
    {
        public override RemoteModelType Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                string? text = reader.GetString();
                if (!string.IsNullOrWhiteSpace(text) &&
                    Enum.TryParse<RemoteModelType>(text, ignoreCase: true, out var parsed) &&
                    Enum.IsDefined(parsed))
                {
                    return parsed;
                }
                return RemoteModelType.Unknown;
            }

            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int raw))
            {
                var candidate = (RemoteModelType)raw;
                return Enum.IsDefined(candidate) ? candidate : RemoteModelType.Unknown;
            }

            throw new JsonException($"Unexpected token {reader.TokenType} when parsing {nameof(RemoteModelType)}.");
        }

        public override void Write(Utf8JsonWriter writer, RemoteModelType value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }

    private sealed class TolerantRemoteButtonConverter : JsonConverter<RemoteButton>
    {
        public override RemoteButton Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                string? text = reader.GetString();
                if (!string.IsNullOrWhiteSpace(text) &&
                    Enum.TryParse<RemoteButton>(text, ignoreCase: true, out var parsed) &&
                    Enum.IsDefined(parsed))
                {
                    return parsed;
                }
                return RemoteButton.None;
            }

            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int raw))
            {
                var candidate = (RemoteButton)raw;
                return Enum.IsDefined(candidate) ? candidate : RemoteButton.None;
            }

            throw new JsonException($"Unexpected token {reader.TokenType} when parsing {nameof(RemoteButton)}.");
        }

        public override void Write(Utf8JsonWriter writer, RemoteButton value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }

    private enum LoadOutcome
    {
        Failed,
        ReadBlocked,
        Loaded,
        Upgraded,
        FutureVersion
    }

    private readonly object _lock = new();
    private readonly string _configFilePath;
    private readonly string _backupFilePath;
    private bool _hasSaveFailure;
    private bool _isReadOnlyDueToFutureVersion;
    private bool _isReadBlocked;
    private AppConfig _current = new();

    public string ConfigFilePath => _configFilePath;

    /// <summary>
    /// True when the on-disk configuration was written by a newer app version.
    /// In this state the configuration is loaded read-only so unknown fields are
    /// never silently discarded by an older build.
    /// </summary>
    public bool IsReadOnlyDueToFutureVersion => Volatile.Read(ref _isReadOnlyDueToFutureVersion);

    /// <summary>
    /// True when the on-disk configuration could not be read due to an I/O or permission error.
    /// Writes are blocked until a subsequent Load() succeeds so the existing file is never overwritten.
    /// </summary>
    public bool IsReadBlocked => Volatile.Read(ref _isReadBlocked);

    public AppConfig Current
    {
        get => Volatile.Read(ref _current);
        private set => Volatile.Write(ref _current, value);
    }

    public bool HasSaveFailure => Volatile.Read(ref _hasSaveFailure);
    public event Action? SaveFailureChanged;

    public ConfigService(string? customPath = null)
    {
        if (!string.IsNullOrEmpty(customPath))
        {
            _configFilePath = customPath;
        }
        else
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string dir = Path.Combine(appData, "RemoteBuddy");
            Directory.CreateDirectory(dir);
            _configFilePath = Path.Combine(dir, "config.json");
        }

        _backupFilePath = _configFilePath + ".bak";
        Current = Load();
    }

    public static bool ReadDiagnosticLoggingEnabled(string? customPath = null)
    {
        string configPath;
        if (!string.IsNullOrEmpty(customPath))
        {
            configPath = customPath;
        }
        else
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            configPath = Path.Combine(appData, "RemoteBuddy", "config.json");
        }

        foreach (string candidate in new[] { configPath, configPath + ".bak" })
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                string json = File.ReadAllText(candidate);
                if (string.IsNullOrWhiteSpace(json)) continue;

                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;

                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (string.Equals(prop.Name, nameof(AppConfig.DiagnosticLoggingEnabled), StringComparison.OrdinalIgnoreCase))
                    {
                        if (prop.Value.ValueKind == JsonValueKind.True) return true;
                        if (prop.Value.ValueKind == JsonValueKind.False) return false;
                    }
                }

                return true;
            }
            catch
            {
                // Ignore read/parse errors and try backup or default to enabled without triggering AppLogger.
            }
        }

        return true;
    }

    public static string ReadLanguageSetting(string? customPath = null)
    {
        string configPath;
        if (!string.IsNullOrEmpty(customPath))
        {
            configPath = customPath;
        }
        else
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            configPath = Path.Combine(appData, "RemoteBuddy", "config.json");
        }

        foreach (string candidate in new[] { configPath, configPath + ".bak" })
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                string json = File.ReadAllText(candidate);
                if (string.IsNullOrWhiteSpace(json)) continue;

                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;

                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (string.Equals(prop.Name, nameof(AppConfig.Language), StringComparison.OrdinalIgnoreCase) &&
                        prop.Value.ValueKind == JsonValueKind.String)
                    {
                        return AppLocalization.NormalizeLanguageCode(prop.Value.GetString());
                    }
                }

                // Primary config is valid JSON without an explicit Language field; use system default
                // rather than falling back to a potentially stale .bak file.
                return AppLocalization.SystemCode;
            }
            catch
            {
                // Ignore read/parse errors and fall back to .bak or system default.
            }
        }

        return AppLocalization.SystemCode;
    }

    public AppConfig Load()
    {
        AppConfig config;
        bool saveFailureChanged;
        lock (_lock)
        {
            config = LoadLocked(out saveFailureChanged);
        }
        if (saveFailureChanged) SaveFailureChanged?.Invoke();
        return config;
    }

    private AppConfig LoadLocked(out bool saveFailureChanged)
    {
        saveFailureChanged = false;
        bool hasMain = File.Exists(_configFilePath);
        if (hasMain)
        {
            var outcome = TryLoadFile(_configFilePath, out var config, out bool upgraded, out bool seeded);
            if (outcome == LoadOutcome.FutureVersion)
            {
                Volatile.Write(ref _isReadBlocked, false);
                EnterFutureVersionReadOnly(config!, _configFilePath);
                saveFailureChanged = true;
                return Current;
            }
            if (outcome == LoadOutcome.ReadBlocked)
            {
                // Do not quarantine or overwrite an unreadable file (e.g. transient AV/backup lock).
                // Load backup read-only if available so the session stays usable without data loss.
                if (File.Exists(_backupFilePath))
                {
                    var backupReadOutcome = TryLoadFile(_backupFilePath, out var backupReadConfig, out _, out _);
                    if (backupReadOutcome == LoadOutcome.FutureVersion)
                    {
                        Volatile.Write(ref _isReadBlocked, false);
                        EnterFutureVersionReadOnly(backupReadConfig!, _backupFilePath);
                        saveFailureChanged = true;
                        return Current;
                    }
                    if (backupReadOutcome is LoadOutcome.Loaded or LoadOutcome.Upgraded && backupReadConfig != null)
                    {
                        Current = backupReadConfig;
                    }
                    else
                    {
                        Current = new AppConfig { Version = AppConfig.CurrentVersion };
                    }
                }
                else
                {
                    Current = new AppConfig { Version = AppConfig.CurrentVersion };
                }

                bool wasReadBlocked = Volatile.Read(ref _isReadBlocked);
                bool wasSaveFailure = Volatile.Read(ref _hasSaveFailure);
                Volatile.Write(ref _isReadBlocked, true);
                Volatile.Write(ref _hasSaveFailure, true);
                saveFailureChanged = !wasReadBlocked || !wasSaveFailure;
                return Current;
            }
            if (outcome != LoadOutcome.Failed)
            {
                var loadedConfig = CompleteLoadedConfigLocked(
                    config!,
                    upgraded,
                    _configFilePath,
                    persistAfterLoad: upgraded || seeded,
                    out saveFailureChanged);
                AppLogger.Info($"Configuration loaded from {_configFilePath}. Devices: {Current.Devices.Count}, Selected: {Current.SelectedDeviceId ?? "none"}", "ConfigService");
                return loadedConfig;
            }
        }

        // If main file exists but failed to load, quarantine it immediately
        // so subsequent saves or backups do not overwrite valid backups with corrupted data
        if (hasMain)
        {
            string corruptPath = _configFilePath + $".corrupt.{DateTime.UtcNow:yyyyMMddHHmmss}";
            try
            {
                File.Move(_configFilePath, corruptPath, overwrite: true);
                AppLogger.Warn($"Preserved corrupt config file as {corruptPath}", "ConfigService");
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Could not move corrupt config file: {ex.Message}", "ConfigService");
            }
        }

        // Fallback to backup if main file was corrupt or missing
        if (File.Exists(_backupFilePath))
        {
            var backupOutcome = TryLoadFile(_backupFilePath, out var backupConfig, out bool backupUpgraded, out _);
            if (backupOutcome == LoadOutcome.FutureVersion)
            {
                Volatile.Write(ref _isReadBlocked, false);
                EnterFutureVersionReadOnly(backupConfig!, _backupFilePath);
                saveFailureChanged = true;
                return Current;
            }
            if (backupOutcome == LoadOutcome.ReadBlocked)
            {
                bool wasReadBlocked = Volatile.Read(ref _isReadBlocked);
                bool wasSaveFailure = Volatile.Read(ref _hasSaveFailure);
                Volatile.Write(ref _isReadBlocked, true);
                Volatile.Write(ref _hasSaveFailure, true);
                saveFailureChanged = !wasReadBlocked || !wasSaveFailure;
                Current = new AppConfig { Version = AppConfig.CurrentVersion };
                return Current;
            }
            if (backupOutcome != LoadOutcome.Failed)
            {
                AppLogger.Warn($"Configuration restored from backup {_backupFilePath}", "ConfigService");
                return CompleteLoadedConfigLocked(
                    backupConfig!,
                    backupUpgraded,
                    _backupFilePath,
                    persistAfterLoad: true,
                    out saveFailureChanged);
            }

            string corruptBackup = _backupFilePath + $".corrupt.{DateTime.UtcNow:yyyyMMddHHmmss}";
            try
            {
                File.Move(_backupFilePath, corruptBackup, overwrite: true);
                AppLogger.Warn($"Preserved corrupt backup file as {corruptBackup}", "ConfigService");
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Could not move corrupt backup file: {ex.Message}", "ConfigService");
            }
        }

        var defaultConfig = CompleteLoadedConfigLocked(
            new AppConfig { Version = AppConfig.CurrentVersion },
            upgraded: false,
            legacyBackupSourcePath: null,
            persistAfterLoad: false,
            out saveFailureChanged);
        AppLogger.Info($"Initialized default configuration for {_configFilePath}", "ConfigService");
        return defaultConfig;
    }

    private AppConfig CompleteLoadedConfigLocked(
        AppConfig loaded,
        bool upgraded,
        string? legacyBackupSourcePath,
        bool persistAfterLoad,
        out bool saveFailureChanged)
    {
        bool wasReadBlocked = Volatile.Read(ref _isReadBlocked);
        Volatile.Write(ref _isReadBlocked, false);
        if (upgraded && !string.IsNullOrEmpty(legacyBackupSourcePath))
        {
            PreserveLegacyV1Backup(legacyBackupSourcePath);
        }
        Current = loaded;
        if (persistAfterLoad)
        {
            SaveLocked(out saveFailureChanged);
            if (wasReadBlocked)
            {
                saveFailureChanged = true;
            }
        }
        else if (wasReadBlocked && _hasSaveFailure)
        {
            Volatile.Write(ref _hasSaveFailure, false);
            saveFailureChanged = true;
        }
        else
        {
            saveFailureChanged = false;
        }
        return Current;
    }

    private void PreserveLegacyV1Backup(string sourcePath)
    {
        string legacyBackupPath = _configFilePath + ".v1.bak";
        if (File.Exists(legacyBackupPath)) return;
        try
        {
            File.Copy(sourcePath, legacyBackupPath, overwrite: false);
            AppLogger.Info($"Preserved pre-upgrade v1 configuration backup at {legacyBackupPath}", "ConfigService");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not create pre-upgrade v1 configuration backup: {ex.Message}", "ConfigService");
        }
    }

    private void EnterFutureVersionReadOnly(AppConfig config, string path)
    {
        Current = config;
        Volatile.Write(ref _isReadOnlyDueToFutureVersion, true);
        Volatile.Write(ref _hasSaveFailure, true);
        AppLogger.Warn(
            $"Configuration at {path} uses version {config.Version}, newer than supported version {AppConfig.CurrentVersion}. " +
            "Loaded read-only; the file will not be overwritten.",
            "ConfigService");
    }

    private static LoadOutcome TryLoadFile(string path, out AppConfig? config, out bool upgraded, out bool seeded)
    {
        upgraded = false;
        seeded = false;
        config = null;
        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warn($"Could not read config file at {path}; preserving existing file without quarantining: {ex.Message}", "ConfigService");
            return LoadOutcome.ReadBlocked;
        }

        try
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return LoadOutcome.Failed;
            }

            // Inspect the schema version before deserializing the full object. A future
            // version may introduce enum values or field types this build cannot parse;
            // deserializing first would misclassify a valid newer config as corrupt and
            // allow it to be quarantined and overwritten.
            using (var doc = JsonDocument.Parse(json))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return LoadOutcome.Failed;
                }

                int? futureVersion = ReadFutureConfigVersion(doc.RootElement);
                if (futureVersion.HasValue)
                {
                    config = new AppConfig { Version = futureVersion.Value };
                    return LoadOutcome.FutureVersion;
                }
            }

            var parsed = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
            if (parsed != null)
            {
                if (parsed.Version > AppConfig.CurrentVersion)
                {
                    config = parsed;
                    return LoadOutcome.FutureVersion;
                }

                parsed.Language = AppLocalization.NormalizeLanguageCode(parsed.Language);
                if (!Enum.IsDefined(parsed.ColorMode)) parsed.ColorMode = ColorMode.System;
                parsed.InputTool ??= new();
                parsed.VoiceInputModes ??= new();
                parsed.VoiceInputModes.Sanitize();
                if (parsed.VoiceInputModes.Active != null)
                {
                    parsed.SyncInputToolFromActiveVoiceMode();
                }
                else if (parsed.HasCompletedOnboarding &&
                         Enum.IsDefined(parsed.InputTool.Tool) &&
                         Enum.IsDefined(parsed.InputTool.TriggerMode) &&
                         !string.IsNullOrWhiteSpace(parsed.InputTool.Shortcut))
                {
                    parsed.VoiceInputModes.Save(new VoiceInputMode
                    {
                        Tool = parsed.InputTool.Tool,
                        TriggerMode = parsed.InputTool.TriggerMode,
                        Shortcut = parsed.InputTool.Shortcut
                    }, 0);
                }
                parsed.CatalogAppIntegrations = CustomApplicationIntegrationPolicy.SanitizeCatalog(parsed.CatalogAppIntegrations);
                parsed.CustomAppIntegrations = CustomApplicationIntegrationPolicy.Sanitize(parsed.CustomAppIntegrations);
                parsed.CustomApplications ??= new();
                parsed.Devices = DeduplicateDevices(parsed.Devices ?? new(), parsed.SelectedDeviceId);
                if (parsed.Version < AppConfig.CurrentVersion)
                {
                    // v2 switches every remote to hook-only interception with explicit in-app
                    // default mappings. Legacy button mappings and per-app overrides are incompatible.
                    foreach (var dev in parsed.Devices)
                    {
                        dev.Mappings = RemoteDevice.CreateDefaultMappings(dev.ModelType);
                        dev.ApplicationButtonProfiles = [];
                        dev.SeededDefaultApplicationProfiles = [];
                        dev.PreferredButtonChannels = [];
                        dev.WheelOverrides = null;
                    }
                    parsed.Version = AppConfig.CurrentVersion;
                    upgraded = true;
                    AppLogger.Info($"Upgraded configuration to v{AppConfig.CurrentVersion}: legacy button mappings ignored and rebuilt from new hook defaults", "ConfigService");
                }
                foreach (var dev in parsed.Devices)
                {
                    dev.CustomName = RemoteDeviceNamePolicy.NormalizeAlias(dev.CustomName) ?? string.Empty;
                    dev.PreferredButtonChannels ??= [];
                    dev.ApplicationButtonProfiles ??= [];
                    dev.SeededDefaultApplicationProfiles ??= [];
                    foreach (var profile in dev.ApplicationButtonProfiles)
                    {
                        profile.Overrides ??= [];
                        int removedOverrides = profile.Overrides.RemoveAll(ov => ov == null || ov.Button == RemoteButton.None);
                        if (removedOverrides > 0)
                        {
                            AppLogger.Info(
                                $"Pruned {removedOverrides} removed button override(s) from device {dev.Id} profile {profile.ExecutablePath}",
                                "ConfigService");
                        }
                        foreach (var ov in profile.Overrides)
                        {
                            ov.SingleClick?.Normalize();
                            ov.DoubleClick?.Normalize();
                            ov.LongPress?.Normalize();
                        }
                        string? derivedPfn = ApplicationButtonProfile.GetPackageFamilyNameFromPath(profile.ExecutablePath);
                        if (string.IsNullOrEmpty(profile.PackageFamilyName))
                        {
                            if (derivedPfn != null)
                            {
                                profile.PackageFamilyName = derivedPfn;
                                AppLogger.Info(
                                    $"Upgraded app mapping to PFN: exe={profile.ExecutablePath}, pfn={derivedPfn}",
                                    "KeyMapping");
                            }
                        }
                        else if (profile.PackageFamilyName.Contains("__", StringComparison.Ordinal) &&
                                 derivedPfn != null &&
                                 !string.Equals(profile.PackageFamilyName, derivedPfn, StringComparison.OrdinalIgnoreCase))
                        {
                            // Older builds stored the whole WindowsApps folder name
                            // ({Name}_{Version}_{Arch}__{PublisherId}) as the PFN, which
                            // never matches GetPackageFamilyName at runtime.
                            AppLogger.Info(
                                $"Repaired stale app mapping PFN: exe={profile.ExecutablePath}, " +
                                $"from={profile.PackageFamilyName}, to={derivedPfn}",
                                "KeyMapping");
                            profile.PackageFamilyName = derivedPfn;
                        }
                    }
                    if (dev.Mappings != null)
                    {
                        int removedMappings = dev.Mappings.RemoveAll(m => m == null || m.Button == RemoteButton.None);
                        if (removedMappings > 0)
                        {
                            AppLogger.Info(
                                $"Pruned {removedMappings} removed button mapping(s) from device {dev.Id}",
                                "ConfigService");
                        }
                    }
                    if (dev.Mappings == null || dev.Mappings.Count == 0)
                    {
                        dev.Mappings = RemoteDevice.CreateDefaultMappings(dev.ModelType);
                    }
                    else
                    {
                        foreach (var mapping in dev.Mappings)
                        {
                            mapping.MigrateLegacyIfNeeded();
                        }
                    }
                    dev.NormalizeWheelOverrides();
                    if (dev.SeedDefaultApplicationProfiles())
                    {
                        seeded = true;
                    }
                }
                config = parsed;
                return upgraded ? LoadOutcome.Upgraded : LoadOutcome.Loaded;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to parse config file at {path}", ex, "ConfigService");
        }

        config = null;
        return LoadOutcome.Failed;
    }

    /// <summary>
    /// Returns the highest future version declared by any Version property in the
    /// root object. Ambiguous/duplicate keys can resolve differently in JsonDocument
    /// and JsonSerializer, so any future version marker must short-circuit
    /// deserialization rather than risk quarantining a valid newer config.
    /// </summary>
    private static int? ReadFutureConfigVersion(JsonElement root)
    {
        int? futureVersion = null;
        foreach (var prop in root.EnumerateObject())
        {
            if (!string.Equals(prop.Name, nameof(AppConfig.Version), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (TryParseVersionNumber(prop.Value, out int version) &&
                version > AppConfig.CurrentVersion &&
                (!futureVersion.HasValue || version > futureVersion.Value))
            {
                futureVersion = version;
            }
        }

        return futureVersion;
    }

    private static bool TryParseVersionNumber(JsonElement value, out int version)
    {
        version = 0;
        if (value.ValueKind == JsonValueKind.Number)
        {
            if (value.TryGetInt32(out version)) return true;
            if (value.TryGetDouble(out double floating) && floating > AppConfig.CurrentVersion)
            {
                version = (int)Math.Ceiling(floating);
                return true;
            }
            return false;
        }

        if (value.ValueKind == JsonValueKind.String &&
            int.TryParse(value.GetString(), out version))
        {
            return true;
        }

        return false;
    }

    public static List<RemoteDevice> DeduplicateDevices(IEnumerable<RemoteDevice> devices, string? preferredSelectedId = null)
    {
        var result = new List<RemoteDevice>();
        var byAddress = new Dictionary<ulong, int>();
        var byId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var dev in devices)
        {
            if (dev == null) continue;

            int existingIndex = -1;
            if (dev.BluetoothAddress != 0 && byAddress.TryGetValue(dev.BluetoothAddress, out int addrIdx))
            {
                existingIndex = addrIdx;
            }
            else if (dev.BluetoothAddress == 0 && !string.IsNullOrEmpty(dev.Id) && byId.TryGetValue(dev.Id, out int idIdx))
            {
                existingIndex = idIdx;
            }
            else if (dev.BluetoothAddress == 0 && string.IsNullOrEmpty(dev.Id) && result.Contains(dev))
            {
                continue;
            }

            if (existingIndex < 0)
            {
                int idx = result.Count;
                result.Add(dev);
                if (dev.BluetoothAddress != 0) byAddress[dev.BluetoothAddress] = idx;
                else if (!string.IsNullOrEmpty(dev.Id)) byId[dev.Id] = idx;
                continue;
            }

            var existing = result[existingIndex];
            bool preferIncoming = !string.IsNullOrEmpty(preferredSelectedId) &&
                string.Equals(dev.Id, preferredSelectedId, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(existing.Id, preferredSelectedId, StringComparison.OrdinalIgnoreCase);

            if (preferIncoming)
            {
                if ((dev.Mappings == null || dev.Mappings.Count == 0) && existing.Mappings is { Count: > 0 })
                {
                    dev.Mappings = existing.Mappings;
                }
                if (string.IsNullOrWhiteSpace(dev.CustomName) && !string.IsNullOrWhiteSpace(existing.CustomName))
                {
                    dev.CustomName = existing.CustomName;
                }
                dev.ContainerId ??= existing.ContainerId;
                dev.WheelOverrides ??= existing.WheelOverrides;
                result[existingIndex] = dev;
            }
            else
            {
                if ((existing.Mappings == null || existing.Mappings.Count == 0) && dev.Mappings is { Count: > 0 })
                {
                    existing.Mappings = dev.Mappings;
                }
                if (string.IsNullOrWhiteSpace(existing.CustomName) && !string.IsNullOrWhiteSpace(dev.CustomName))
                {
                    existing.CustomName = dev.CustomName;
                }
                existing.ContainerId ??= dev.ContainerId;
                existing.WheelOverrides ??= dev.WheelOverrides;
            }
        }

        return result;
    }

    public RemoteDevice UpsertDevice(RemoteDevice device, bool select = true, bool save = true)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (IsReadOnlyDueToFutureVersion) return device;
        RemoteDevice canonical;
        bool saveFailureChanged = false;
        lock (_lock)
        {
            canonical = UpsertDeviceLocked(Current, device, select);
            if (save)
            {
                SaveLocked(out saveFailureChanged);
            }
        }
        if (saveFailureChanged) SaveFailureChanged?.Invoke();
        return canonical;
    }

    private static RemoteDevice UpsertDeviceLocked(
        AppConfig config,
        RemoteDevice device,
        bool select,
        bool overwriteCustomName = false,
        string? customNameOverride = null)
    {
        RemoteDevice canonical;
        if (string.IsNullOrEmpty(device.Id))
        {
            device.Id = device.BluetoothAddress != 0
                ? device.BluetoothAddress.ToString("X12")
                : Guid.NewGuid().ToString("N");
        }

        var existing = config.Devices.FirstOrDefault(d => d.MatchesPhysicalDevice(device));
        if (existing != null)
        {
            if (!string.IsNullOrWhiteSpace(device.Name)) existing.Name = device.Name;
            if (overwriteCustomName)
            {
                existing.CustomName = RemoteDeviceNamePolicy.NormalizeAlias(customNameOverride ?? device.CustomName) ?? string.Empty;
            }
            if (device.ModelType != RemoteModelType.Unknown) existing.ApplyModelTypeChange(device.ModelType);
            if (device.ContainerId.HasValue) existing.ContainerId = device.ContainerId;
            if (!string.IsNullOrEmpty(device.HidDevicePath))
            {
                existing.HidDevicePath = device.HidDevicePath;
                existing.HidUsagePage = device.HidUsagePage;
                existing.HidUsage = device.HidUsage;
                existing.HidReportLength = device.HidReportLength;
                existing.HidCaptureStatus = device.HidCaptureStatus;
            }
            if (existing.Mappings == null || existing.Mappings.Count == 0)
            {
                existing.Mappings = device.Mappings is { Count: > 0 }
                    ? device.Mappings
                    : RemoteDevice.CreateDefaultMappings(existing.ModelType);
            }
            if (existing.WheelOverrides == null && device.WheelOverrides != null)
            {
                existing.WheelOverrides = device.WheelOverrides.ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value.Clone(),
                    StringComparer.Ordinal);
            }

            config.Devices.RemoveAll(d => !ReferenceEquals(d, existing) && d.MatchesPhysicalDevice(device));
            canonical = existing;
        }
        else
        {
            device.CustomName = RemoteDeviceNamePolicy.NormalizeAlias(
                overwriteCustomName ? (customNameOverride ?? device.CustomName) : device.CustomName) ?? string.Empty;
            if (device.Mappings == null || device.Mappings.Count == 0)
            {
                device.Mappings = RemoteDevice.CreateDefaultMappings(device.ModelType);
            }
            config.Devices.Add(device);
            canonical = device;
        }

        canonical.SeedDefaultApplicationProfiles();

        if (select)
        {
            config.SelectedDeviceId = canonical.Id;
        }
        return canonical;
    }

    public bool UpdateDeviceCustomName(string deviceId, string? rawAlias, bool save = true)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return false;
        }
        if (IsReadOnlyDueToFutureVersion) return false;

        bool saveFailureChanged = false;
        lock (_lock)
        {
            var target = Current.Devices.FirstOrDefault(d => string.Equals(d.Id, deviceId, StringComparison.OrdinalIgnoreCase));
            if (target == null)
            {
                return false;
            }

            string normalized = RemoteDeviceNamePolicy.NormalizeAlias(rawAlias) ?? string.Empty;
            if (string.Equals(target.CustomName, normalized, StringComparison.Ordinal))
            {
                return false;
            }

            target.CustomName = normalized;
            AppLogger.Info(
                $"SETTINGS REMOTE_ALIAS updated device={target.Id} addr=0x{target.BluetoothAddress:X12} has_alias={!string.IsNullOrEmpty(normalized)}",
                "ConfigService");
            if (save)
            {
                SaveLocked(out saveFailureChanged);
            }
        }

        if (saveFailureChanged) SaveFailureChanged?.Invoke();
        return true;
    }

    public bool TrySaveOnboarding(
        InputToolConfig? tool,
        RemoteDevice? device,
        bool? completed,
        out RemoteDevice? savedDevice,
        string? customNameOverride = null,
        int? voiceModeIndex = null,
        string? voiceModeName = null,
        bool activateSavedVoiceMode = false)
    {
        bool saved;
        bool saveFailureChanged;
        savedDevice = null;
        if (IsReadOnlyDueToFutureVersion) return false;
        lock (_lock)
        {
            var draft = CreateSnapshot(Current);
            if (tool != null)
            {
                var modes = draft.VoiceInputModes;
                int targetIndex = voiceModeIndex ?? modes.ActiveIndex;
                string? name = RemoteDeviceNamePolicy.NormalizeAlias(voiceModeName);
                if (string.Equals(name, VoiceInputMode.DefaultName(tool.Tool, tool.Shortcut), StringComparison.Ordinal))
                    name = null;

                if (!modes.Save(new VoiceInputMode
                {
                    Tool = tool.Tool,
                    TriggerMode = tool.TriggerMode,
                    Shortcut = tool.Shortcut,
                    Name = name ?? string.Empty
                }, targetIndex)) return false;

                if (activateSavedVoiceMode)
                {
                    modes.Select(targetIndex);
                }

                draft.SyncInputToolFromActiveVoiceMode();
            }
            Apply(draft, cloneIncomingDevice: true);
            saved = SaveLocked(out saveFailureChanged, CreateSnapshot(draft));
            if (saved)
            {
                if (tool != null)
                {
                    Current.VoiceInputModes = draft.VoiceInputModes;
                    Current.SyncInputToolFromActiveVoiceMode();
                }
                savedDevice = Apply(Current, cloneIncomingDevice: false);
            }
        }
        if (saveFailureChanged) SaveFailureChanged?.Invoke();
        return saved;

        RemoteDevice? Apply(AppConfig config, bool cloneIncomingDevice)
        {
            if (completed is true) config.HasCompletedOnboarding = true;
            if (completed.HasValue) config.HasSkippedOnboarding = !completed.Value;
            if (device == null) return null;
            var target = cloneIncomingDevice ? CloneDevice(device) : device;
            return UpsertDeviceLocked(
                config,
                target,
                select: true,
                overwriteCustomName: customNameOverride != null,
                customNameOverride: customNameOverride);
        }
    }

    public bool TrySelectVoiceInputMode(int index, out VoiceInputMode? activeMode)
    {
        activeMode = null;
        if (IsReadOnlyDueToFutureVersion) return false;

        bool saved;
        bool saveFailureChanged;
        lock (_lock)
        {
            var draft = CreateSnapshot(Current);
            if (!draft.VoiceInputModes.Select(index)) return false;
            draft.SyncInputToolFromActiveVoiceMode();
            saved = SaveLocked(out saveFailureChanged, CreateSnapshot(draft));
            if (saved)
            {
                Current.VoiceInputModes.Select(index);
                Current.SyncInputToolFromActiveVoiceMode();
                activeMode = Current.VoiceInputModes.Active?.Clone();
            }
        }

        if (saveFailureChanged) SaveFailureChanged?.Invoke();
        return saved;
    }

    public bool TryRemoveVoiceInputMode(int index, out bool removedActive, out VoiceInputMode? activeMode)
    {
        removedActive = false;
        activeMode = null;
        if (IsReadOnlyDueToFutureVersion) return false;

        bool saved;
        bool saveFailureChanged;
        lock (_lock)
        {
            var draft = CreateSnapshot(Current);
            removedActive = draft.VoiceInputModes.ActiveIndex == index;
            if (!draft.VoiceInputModes.RemoveAt(index))
            {
                removedActive = false;
                return false;
            }
            draft.SyncInputToolFromActiveVoiceMode();
            if (draft.VoiceInputModes.Active == null)
            {
                draft.InputTool.Shortcut = string.Empty;
            }
            saved = SaveLocked(out saveFailureChanged, CreateSnapshot(draft));
            if (saved)
            {
                Current.VoiceInputModes.RemoveAt(index);
                Current.SyncInputToolFromActiveVoiceMode();
                if (Current.VoiceInputModes.Active == null)
                {
                    Current.InputTool.Shortcut = string.Empty;
                }
                activeMode = Current.VoiceInputModes.Active?.Clone();
            }
            else
            {
                removedActive = false;
            }
        }

        if (saveFailureChanged) SaveFailureChanged?.Invoke();
        return saved;
    }

    public bool TryUpdateVoiceInputModeName(int index, string? rawName)
    {
        if (IsReadOnlyDueToFutureVersion) return false;

        bool saved;
        bool saveFailureChanged;
        lock (_lock)
        {
            var draft = CreateSnapshot(Current);
            if (!draft.VoiceInputModes.RenameAt(index, rawName))
            {
                return false;
            }
            saved = SaveLocked(out saveFailureChanged, CreateSnapshot(draft));
            if (saved)
            {
                Current.VoiceInputModes.RenameAt(index, rawName);
            }
        }

        if (saveFailureChanged) SaveFailureChanged?.Invoke();
        return saved;
    }

    public AppConfig GetSnapshot()
    {
        lock (_lock)
        {
            return CreateSnapshot(Current);
        }
    }

    public T Read<T>(Func<AppConfig, T> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        lock (_lock)
        {
            return selector(Current);
        }
    }

    public void Update(Action<AppConfig> mutator, bool save = true)
    {
        ArgumentNullException.ThrowIfNull(mutator);
        if (IsReadOnlyDueToFutureVersion) return;
        bool saveFailureChanged = false;
        lock (_lock)
        {
            if (IsReadOnlyDueToFutureVersion) return;
            mutator(Current);
            if (save)
            {
                SaveLocked(out saveFailureChanged);
            }
        }
        if (saveFailureChanged) SaveFailureChanged?.Invoke();
    }

    public bool Save()
    {
        if (IsReadOnlyDueToFutureVersion) return false;
        bool succeeded;
        bool saveFailureChanged;
        lock (_lock)
        {
            succeeded = SaveLocked(out saveFailureChanged);
        }
        if (saveFailureChanged) SaveFailureChanged?.Invoke();
        return succeeded;
    }

    private bool SaveLocked(out bool saveFailureChanged, AppConfig? snapshot = null)
    {
        bool succeeded = TryWriteSnapshotLocked(snapshot);
        bool hasFailure = !succeeded;
        saveFailureChanged = _hasSaveFailure != hasFailure;
        Volatile.Write(ref _hasSaveFailure, hasFailure);
        return succeeded;
    }

    private bool TryWriteSnapshotLocked(AppConfig? snapshot = null)
    {
        if (IsReadOnlyDueToFutureVersion)
        {
            AppLogger.Warn("Refusing to save a configuration written by a newer app version.", "ConfigService");
            return false;
        }
        if (IsReadBlocked)
        {
            AppLogger.Warn("Refusing to save configuration while existing config file could not be read.", "ConfigService");
            return false;
        }

        string tempFile = _configFilePath + $".{Guid.NewGuid():N}.tmp";
        bool cleanupNeeded = true;
        try
        {
            snapshot ??= CreateSnapshot(Current);
            string? dir = Path.GetDirectoryName(_configFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(snapshot, JsonOptions);
            File.WriteAllText(tempFile, json);

            if (File.Exists(_configFilePath))
            {
                try
                {
                    File.Replace(tempFile, _configFilePath, _backupFilePath, ignoreMetadataErrors: true);
                    cleanupNeeded = false;
                }
                catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
                {
                    AppLogger.Warn($"File.Replace failed ({ex.Message}), falling back to direct copy", "ConfigService");
                    File.Copy(_configFilePath, _backupFilePath, overwrite: true);
                    File.Move(tempFile, _configFilePath, overwrite: true);
                    cleanupNeeded = false;
                }
            }
            else
            {
                File.Move(tempFile, _configFilePath, overwrite: true);
                cleanupNeeded = false;
                try
                {
                    File.Copy(_configFilePath, _backupFilePath, overwrite: true);
                }
                catch { }
            }

            AppLogger.Info($"Configuration safely saved to {_configFilePath}", "ConfigService");
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"Failed to save configuration to {_configFilePath}", ex, "ConfigService");
            return false;
        }
        finally
        {
            if (cleanupNeeded && File.Exists(tempFile))
            {
                try { File.Delete(tempFile); } catch { }
            }
        }
    }

    private static AppConfig CreateSnapshot(AppConfig source)
    {
        var input = source.InputTool ?? new InputToolConfig();
        return new AppConfig
        {
            Version = source.Version,
            Language = source.Language,
            ColorMode = source.ColorMode,
            LaunchAtStartup = source.LaunchAtStartup,
            MinimizeToTrayOnClose = source.MinimizeToTrayOnClose,
            ReceiveUpdateNotifications = source.ReceiveUpdateNotifications,
            DiagnosticLoggingEnabled = source.DiagnosticLoggingEnabled,
            HideAllActionFeedback = source.HideAllActionFeedback,
            HideSuccessActionFeedback = source.HideSuccessActionFeedback,
            HasCompletedOnboarding = source.HasCompletedOnboarding,
            HasSkippedOnboarding = source.HasSkippedOnboarding,
            NextGeneralTipIndex = source.NextGeneralTipIndex,
            VoiceAutoStopMinutes = source.VoiceAutoStopMinutes,
            SelectedDeviceId = source.SelectedDeviceId,
            InputTool = new InputToolConfig
            {
                Tool = input.Tool,
                TriggerMode = input.TriggerMode,
                Shortcut = input.Shortcut,
                PreferredAudioInputDevice = input.PreferredAudioInputDevice
            },
            VoiceInputModes = (source.VoiceInputModes ?? new()).Clone(),
            CatalogAppIntegrations = CustomApplicationIntegrationPolicy.SanitizeCatalog(source.CatalogAppIntegrations),
            CustomAppIntegrations = CustomApplicationIntegrationPolicy.Sanitize(source.CustomAppIntegrations),
            CustomApplications = (source.CustomApplications ?? [])
                .Select(app => app.Clone())
                .ToList(),
            Devices = DeduplicateDevices(source.Devices ?? [], source.SelectedDeviceId)
                .Select(CloneDevice)
                .ToList()
        };
    }

    private static RemoteDevice CloneDevice(RemoteDevice d) => new()
    {
        Id = d.Id,
        BluetoothAddress = d.BluetoothAddress,
        ContainerId = d.ContainerId,
        Name = d.Name,
        CustomName = d.CustomName,
        ModelType = d.ModelType,
        Gain = d.Gain,
        VoiceButtonMode = d.VoiceButtonMode,
        PreferredButtonChannels = new(d.PreferredButtonChannels.ToArray()),
        ApplicationButtonProfiles = d.ApplicationButtonProfiles.Select(profile => profile.Clone()).ToList(),
        SeededDefaultApplicationProfiles = [.. (d.SeededDefaultApplicationProfiles ?? [])],
        Mappings = (d.Mappings ?? [])
            .Select(m => m.Clone())
            .ToList(),
        WheelOverrides = d.WheelOverrides == null
            ? null
            : d.WheelOverrides.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.Clone(),
                StringComparer.Ordinal)
    };
}
