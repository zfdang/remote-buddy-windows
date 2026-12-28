// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Config;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.ViewModels;

public enum BackupDialogMode
{
    Export,
    Import,
    Share
}

public sealed partial class BackupDialogViewModel : ObservableObject
{
    private readonly BackupKind _kind;
    private readonly BackupDialogMode _mode;
    private readonly CommonPhraseStore? _phraseStore;
    private readonly ConfigService? _configService;
    private readonly RemoteDevice? _targetDevice;
    private readonly RemoteModelType _targetModel;
    private readonly Func<IReadOnlyList<InstalledAppDescriptor>> _getInstalledApps;

    private byte[] _exportBytes = [];
    private long _phraseSnapshotRevision;
    private PhraseMerge? _pendingPhraseMerge;
    private MappingImportPlan? _pendingMappingPlan;

    public BackupKind Kind => _kind;
    public BackupDialogMode Mode => _mode;

    public bool IsExportMode => _mode == BackupDialogMode.Export;
    public bool IsImportMode => _mode == BackupDialogMode.Import;
    public bool IsShareMode => _mode == BackupDialogMode.Share;
    public bool IsMappingsKind => _kind == BackupKind.Mappings;

    public string WindowTitle => (_kind, _mode) switch
    {
        (BackupKind.Phrases, BackupDialogMode.Export) => AppLocalization.Get("Backup_DialogTitle_ExportPhrases"),
        (BackupKind.Phrases, BackupDialogMode.Import) => AppLocalization.Get("Backup_DialogTitle_ImportPhrases"),
        (BackupKind.Phrases, BackupDialogMode.Share) => AppLocalization.Get("Backup_DialogTitle_SharePhrases"),
        (BackupKind.Mappings, BackupDialogMode.Export) => AppLocalization.Get("Backup_DialogTitle_ExportMappings"),
        (BackupKind.Mappings, BackupDialogMode.Import) => AppLocalization.Get("Backup_DialogTitle_ImportMappings"),
        (BackupKind.Mappings, BackupDialogMode.Share) => AppLocalization.Get("Backup_DialogTitle_ShareMappings"),
        _ => AppLocalization.Get("Backup_MenuTitle")
    };

    public string DescriptionText => (_kind, _mode) switch
    {
        (BackupKind.Phrases, BackupDialogMode.Export) => AppLocalization.Get("Backup_Export_Desc_Phrases"),
        (BackupKind.Phrases, BackupDialogMode.Import) => AppLocalization.Get("Backup_Import_Desc_Phrases"),
        (BackupKind.Phrases, BackupDialogMode.Share) => AppLocalization.Get("Backup_Share_Desc_Phrases"),
        (BackupKind.Mappings, BackupDialogMode.Export) => AppLocalization.Get("Backup_Export_Desc_Mappings"),
        (BackupKind.Mappings, BackupDialogMode.Import) => AppLocalization.Get("Backup_Import_Desc_Mappings"),
        (BackupKind.Mappings, BackupDialogMode.Share) => AppLocalization.Get("Backup_Share_Desc_Mappings"),
        _ => string.Empty
    };

    public string TargetRemoteBadge { get; }
    public string DefaultFileName => SettingsBackupCodec.BuildDefaultFileName(_kind, _targetModel);
    public string ExportJsonText => Encoding.UTF8.GetString(_exportBytes);
    public string ExportSummaryText { get; }

    public int OmittedBindingCount { get; }
    public bool HasOmittedBindings => OmittedBindingCount > 0;
    public string OmittedWarningText => HasOmittedBindings
        ? AppLocalization.Format("Backup_OmittedWarning", OmittedBindingCount)
        : string.Empty;

    public bool IsTooLargeToShare => _exportBytes.Length > SettingsBackupConstants.ShareByteLimit;
    public bool CanShare => IsShareMode && _exportBytes.Length > 0 && !IsTooLargeToShare;
    public string ShareTooLargeWarning => IsTooLargeToShare
        ? AppLocalization.Get("Backup_Share_TooLarge")
        : string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShareTitlePreview))]
    private string _shareTopic = string.Empty;

    public string ShareTitlePreview
    {
        get
        {
            string topic = string.IsNullOrWhiteSpace(ShareTopic) ? _kind.DefaultTopic() : ShareTopic.Trim();
            string raw = $"[{SettingsBackupConstants.PlatformWindows}] [{RemoteBackupModel.ToBackupShortName(_targetModel)}] {topic}";
            return raw.Length > 150 ? raw[..149] + "…" : raw;
        }
    }

    [ObservableProperty]
    private string _pastedJsonText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    [NotifyPropertyChangedFor(nameof(CanConfirmImport))]
    private string _previewSummary = string.Empty;

    [ObservableProperty]
    private string _previewDetail = string.Empty;

    public bool HasPreview => !string.IsNullOrEmpty(PreviewSummary);
    public bool CanConfirmImport => IsImportMode && (_pendingPhraseMerge != null || _pendingMappingPlan != null);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorMessage = string.Empty;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _statusMessage = string.Empty;

    public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);

    public bool ImportSucceeded { get; private set; }

    public static BackupDialogViewModel ForPhrases(
        CommonPhraseStore store,
        RemoteDevice? selectedDevice,
        BackupDialogMode mode) =>
        new(BackupKind.Phrases, mode, store, null, selectedDevice, selectedDevice?.ModelType ?? RemoteModelType.XiaomiRC001, null);

    public static BackupDialogViewModel ForMappings(
        ConfigService config,
        RemoteDevice targetDevice,
        BackupDialogMode mode,
        Func<IReadOnlyList<InstalledAppDescriptor>>? getInstalledApps = null) =>
        new(BackupKind.Mappings, mode, null, config, targetDevice, targetDevice.ModelType, getInstalledApps);

    private BackupDialogViewModel(
        BackupKind kind,
        BackupDialogMode mode,
        CommonPhraseStore? phraseStore,
        ConfigService? configService,
        RemoteDevice? targetDevice,
        RemoteModelType targetModel,
        Func<IReadOnlyList<InstalledAppDescriptor>>? getInstalledApps)
    {
        _kind = kind;
        _mode = mode;
        _phraseStore = phraseStore;
        _configService = configService;
        _targetDevice = targetDevice;
        _targetModel = targetModel;
        _getInstalledApps = getInstalledApps ?? DefaultGetInstalledApps;

        string modelDisplay = RemoteBackupModel.DisplayModelName(RemoteBackupModel.ToBackupModelId(_targetModel));
        TargetRemoteBadge = targetDevice != null && !string.Equals(targetDevice.DisplayName, modelDisplay, StringComparison.OrdinalIgnoreCase)
            ? $"{targetDevice.DisplayName} · {modelDisplay}"
            : modelDisplay;

        if (_mode is BackupDialogMode.Export or BackupDialogMode.Share)
        {
            if (_kind == BackupKind.Phrases && _phraseStore != null)
            {
                _exportBytes = SettingsBackupCodec.EncodePhrases(_phraseStore.Archive, _targetModel);
                int count = _phraseStore.Archive.Entries.Count;
                ExportSummaryText = AppLocalization.Format("Backup_ExportSummary_Phrases", count, FormatSize(_exportBytes.Length));
            }
            else if (_kind == BackupKind.Mappings && _configService != null && _targetDevice != null)
            {
                var result = MappingBackupCodec.Export(_targetDevice, _configService.Current.CustomApplications);
                _exportBytes = result.Data;
                OmittedBindingCount = result.OmittedBindings.Count;
                ExportSummaryText = AppLocalization.Format(
                    "Backup_ExportSummary_Mappings",
                    result.ScopeCount,
                    result.BindingCount,
                    FormatSize(_exportBytes.Length));
            }
            else
            {
                ExportSummaryText = string.Empty;
            }
        }
        else
        {
            ExportSummaryText = string.Empty;
        }
    }

    public void SaveExportToFile(string path)
    {
        ClearMessages();
        try
        {
            string temp = path + $".{Guid.NewGuid():N}.tmp";
            try
            {
                File.WriteAllBytes(temp, _exportBytes);
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    try { File.Delete(temp); } catch { }
                }
            }
            StatusMessage = AppLocalization.Get("Backup_ExportSaved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Error("Failed to save backup file.", ex, nameof(BackupDialogViewModel));
            ErrorMessage = AppLocalization.Get("Backup_Error_Save");
        }
    }

    public string BuildShareUrl()
    {
        string pasteHint = AppLocalization.Get("Backup_Share_PasteHint");
        return SettingsBackupCodec.BuildShareUrl(_kind, _targetModel, ShareTopic, pasteHint);
    }

    public void MarkCopied()
    {
        ErrorMessage = string.Empty;
        StatusMessage = AppLocalization.Get("Backup_Copied");
    }

    public void MarkShareOpened()
    {
        ErrorMessage = string.Empty;
        StatusMessage = AppLocalization.Get("Backup_Share_Opened");
    }

    public void LoadFromFile(string path)
    {
        ClearImportState();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > SettingsBackupConstants.ByteLimit)
            {
                ErrorMessage = BackupErrorException.FormatMessage(BackupErrorCode.TooLarge);
                return;
            }
            byte[] data = new byte[(int)stream.Length];
            stream.ReadExactly(data);
            AnalyzeBytes(data);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Error("Failed to read backup file.", ex, nameof(BackupDialogViewModel));
            ErrorMessage = AppLocalization.Get("Backup_Error_Read");
        }
    }

    public void ParsePastedText()
    {
        ClearImportState();
        try
        {
            byte[] data = SettingsBackupCodec.PastedData(PastedJsonText);
            AnalyzeBytes(data);
        }
        catch (BackupErrorException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public void AnalyzeBytes(byte[] data)
    {
        ClearImportState();
        try
        {
            var envelope = SettingsBackupCodec.Decode(data, _kind, _targetModel);
            if (_kind == BackupKind.Phrases && _phraseStore != null)
            {
                _phraseSnapshotRevision = _phraseStore.Revision;
                var merge = SettingsBackupCodec.PlanPhraseMerge(_phraseStore.Archive, envelope, _targetModel);
                _pendingPhraseMerge = merge;
                PreviewSummary = AppLocalization.Format(
                    "Backup_Preview_Phrases",
                    merge.Added,
                    merge.Reused,
                    merge.ChangedKeys.Count);
                PreviewDetail = AppLocalization.Get("Backup_Import_PhrasesMergeNote");
            }
            else if (_kind == BackupKind.Mappings && _configService != null && _targetDevice != null)
            {
                var installed = _getInstalledApps();
                var plan = MappingBackupCodec.PlanImport(
                    _targetDevice,
                    _configService.Current.CustomApplications,
                    envelope,
                    installed);
                _pendingMappingPlan = plan;
                PreviewSummary = AppLocalization.Format(
                    "Backup_Preview_Mappings",
                    plan.ScopeCount,
                    plan.AppScopeCount,
                    plan.ChangedBindingCount);
                PreviewDetail = AppLocalization.Get("Backup_Import_MappingsReplaceNote");
            }
            OnPropertyChanged(nameof(CanConfirmImport));
        }
        catch (BackupErrorException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    public bool ConfirmImport()
    {
        ErrorMessage = string.Empty;
        try
        {
            if (_kind == BackupKind.Phrases && _phraseStore != null && _pendingPhraseMerge != null)
            {
                _phraseStore.ApplyMerge(_pendingPhraseMerge, _phraseSnapshotRevision);
                ImportSucceeded = true;
                StatusMessage = AppLocalization.Get("Backup_ImportSuccess");
                return true;
            }
            if (_kind == BackupKind.Mappings && _configService != null && _targetDevice != null && _pendingMappingPlan != null)
            {
                MappingBackupCodec.ApplyImport(_configService, _targetDevice, _pendingMappingPlan);
                ImportSucceeded = true;
                StatusMessage = AppLocalization.Get("Backup_ImportSuccess");
                return true;
            }
            return false;
        }
        catch (BackupErrorException ex)
        {
            ErrorMessage = ex.Message;
            return false;
        }
    }

    private void ClearMessages()
    {
        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;
    }

    private void ClearImportState()
    {
        ClearMessages();
        _pendingPhraseMerge = null;
        _pendingMappingPlan = null;
        PreviewSummary = string.Empty;
        PreviewDetail = string.Empty;
        OnPropertyChanged(nameof(CanConfirmImport));
    }

    private static string FormatSize(int bytes) =>
        bytes < 1024 ? $"{bytes} B" : $"{bytes / 1024.0:0.0} KB";

    private static IReadOnlyList<InstalledAppDescriptor> DefaultGetInstalledApps() =>
        InstalledApplicationCatalog.GetInstalledApplications()
            .Select(app => new InstalledAppDescriptor(
                app.DisplayName,
                app.ExecutablePath,
                app.PackageFamilyName,
                app.ApplicationUserModelId))
            .ToArray();
}
