// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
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

public sealed partial class BackupScopeOptionViewModel : ObservableObject
{
    private readonly Action _onSelectionChanged;

    public string ScopeId { get; }
    public string DisplayName { get; }
    public bool IsGlobal { get; }
    public int BindingCount { get; }
    public bool ExistsOnTarget { get; }
    public bool ShowActionTag { get; }

    public string ActionTagText => ExistsOnTarget
        ? AppLocalization.Get("Backup_ScopeTag_Replace")
        : AppLocalization.Get("Backup_ScopeTag_Create");

    public bool IsCreateTag => ShowActionTag && !ExistsOnTarget;

    public string DetailText
    {
        get
        {
            string countText = AppLocalization.Format("Backup_Scope_BindingCount", BindingCount);
            return !IsGlobal && !string.IsNullOrWhiteSpace(ScopeId) && !string.Equals(ScopeId, DisplayName, StringComparison.OrdinalIgnoreCase)
                ? $"{ScopeId} · {countText}"
                : countText;
        }
    }

    [ObservableProperty]
    private bool _isSelected = true;

    public BackupScopeOptionViewModel(
        MappingScopeDescriptor descriptor,
        bool showActionTag,
        Action onSelectionChanged)
    {
        ScopeId = descriptor.ScopeId;
        DisplayName = descriptor.DisplayName;
        IsGlobal = descriptor.IsGlobal;
        BindingCount = descriptor.BindingCount;
        ExistsOnTarget = descriptor.ExistsOnTarget;
        ShowActionTag = showActionTag;
        _onSelectionChanged = onSelectionChanged;
    }

    partial void OnIsSelectedChanged(bool value) => _onSelectionChanged();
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
    private readonly string _operationId = BackupDiagnostics.NewOperationId();

    private byte[] _exportBytes = [];
    private long _phraseSnapshotRevision;
    private PhraseMerge? _pendingPhraseMerge;
    private SettingsBackupEnvelope? _decodedImportEnvelope;
    private MappingImportPlan? _pendingMappingPlan;
    private bool _suppressScopeCallbacks;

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
    public string ShareCategoryText => _kind.DiscussionCategory();

    public ObservableCollection<BackupScopeOptionViewModel> ExportScopeOptions { get; } = [];
    public ObservableCollection<BackupScopeOptionViewModel> ImportScopeOptions { get; } = [];
    public ObservableCollection<string> DiffLines { get; } = [];

    public bool ShowExportScopeSelector => IsMappingsKind && (IsExportMode || IsShareMode) && ExportScopeOptions.Count > 0;
    public bool ShowImportScopeSelector => IsMappingsKind && IsImportMode && ImportScopeOptions.Count > 0;
    public bool HasDiffLines => DiffLines.Count > 0;

    [ObservableProperty]
    private string _exportJsonText = string.Empty;

    [ObservableProperty]
    private string _exportSummaryText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOmittedBindings))]
    [NotifyPropertyChangedFor(nameof(OmittedWarningText))]
    private int _omittedBindingCount;

    public bool HasOmittedBindings => OmittedBindingCount > 0;
    public string OmittedWarningText => HasOmittedBindings
        ? AppLocalization.Format("Backup_OmittedWarning", OmittedBindingCount)
        : string.Empty;

    public bool IsTooLargeToShare => _exportBytes.Length > SettingsBackupConstants.ShareByteLimit;
    public bool CanExport => IsExportMode && _exportBytes.Length > 0;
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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPhraseBindingWarning))]
    private string _phraseBindingWarningText = string.Empty;

    public bool HasPhraseBindingWarning => !string.IsNullOrEmpty(PhraseBindingWarningText);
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
        RemoteDevice selectedDevice,
        BackupDialogMode mode)
    {
        ArgumentNullException.ThrowIfNull(selectedDevice);
        return new(BackupKind.Phrases, mode, store, null, selectedDevice, selectedDevice.ModelType, null);
    }

    public static BackupDialogViewModel ForMappings(
        ConfigService config,
        RemoteDevice targetDevice,
        BackupDialogMode mode,
        Func<IReadOnlyList<InstalledAppDescriptor>>? getInstalledApps = null)
    {
        ArgumentNullException.ThrowIfNull(targetDevice);
        return new(BackupKind.Mappings, mode, null, config, targetDevice, targetDevice.ModelType, getInstalledApps);
    }

    private BackupDialogViewModel(
        BackupKind kind,
        BackupDialogMode mode,
        CommonPhraseStore? phraseStore,
        ConfigService? configService,
        RemoteDevice targetDevice,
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
        TargetRemoteBadge = !string.Equals(targetDevice.DisplayName, modelDisplay, StringComparison.OrdinalIgnoreCase)
            ? $"{targetDevice.DisplayName} · {modelDisplay}"
            : modelDisplay;

        if (_mode is BackupDialogMode.Export or BackupDialogMode.Share)
        {
            if (_kind == BackupKind.Phrases && _phraseStore != null)
            {
                try
                {
                    _exportBytes = SettingsBackupCodec.EncodePhrases(_phraseStore.Archive, _targetModel, _operationId);
                    ExportJsonText = Encoding.UTF8.GetString(_exportBytes);
                    int count = _phraseStore.Archive.Entries.Count;
                    ExportSummaryText = AppLocalization.Format("Backup_ExportSummary_Phrases", count, FormatSize(_exportBytes.Length));
                }
                catch (BackupErrorException ex)
                {
                    ErrorMessage = ex.Message;
                }
            }
            else if (_kind == BackupKind.Mappings && _configService != null && _targetDevice != null)
            {
                foreach (var desc in MappingBackupCodec.InspectExportScopes(_targetDevice, _configService.Current.CustomApplications))
                {
                    ExportScopeOptions.Add(new BackupScopeOptionViewModel(desc, showActionTag: false, RebuildMappingExport));
                }
                OnPropertyChanged(nameof(ShowExportScopeSelector));
                RebuildMappingExport();
            }
        }
    }

    public void SelectAllExportScopes() => SetAllScopes(ExportScopeOptions, true, RebuildMappingExport);
    public void SelectNoExportScopes() => SetAllScopes(ExportScopeOptions, false, RebuildMappingExport);
    public void SelectAllImportScopes() => SetAllScopes(ImportScopeOptions, true, ReplanMappingImport);
    public void SelectNoImportScopes() => SetAllScopes(ImportScopeOptions, false, ReplanMappingImport);

    private void SetAllScopes(
        ObservableCollection<BackupScopeOptionViewModel> options,
        bool selected,
        Action refresh)
    {
        _suppressScopeCallbacks = true;
        try
        {
            foreach (var item in options)
            {
                item.IsSelected = selected;
            }
        }
        finally
        {
            _suppressScopeCallbacks = false;
        }
        refresh();
    }

    private void RebuildMappingExport()
    {
        if (_suppressScopeCallbacks || _kind != BackupKind.Mappings || _configService == null || _targetDevice == null)
        {
            return;
        }

        ClearMessages();
        var selectedIds = ExportScopeOptions
            .Where(s => s.IsSelected)
            .Select(s => s.ScopeId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (selectedIds.Count == 0)
        {
            _exportBytes = [];
            ExportJsonText = string.Empty;
            ExportSummaryText = string.Empty;
            OmittedBindingCount = 0;
            ErrorMessage = BackupErrorException.FormatMessage(BackupErrorCode.EmptySelection);
            NotifyExportStateChanged();
            return;
        }

        try
        {
            var result = MappingBackupCodec.Export(
                _targetDevice,
                _configService.Current.CustomApplications,
                selectedIds,
                _operationId);
            _exportBytes = result.Data;
            ExportJsonText = Encoding.UTF8.GetString(_exportBytes);
            OmittedBindingCount = result.OmittedBindings.Count;
            ExportSummaryText = AppLocalization.Format(
                "Backup_ExportSummary_Mappings",
                result.ScopeCount,
                result.BindingCount,
                FormatSize(_exportBytes.Length));
        }
        catch (BackupErrorException ex)
        {
            _exportBytes = [];
            ExportJsonText = string.Empty;
            ExportSummaryText = string.Empty;
            OmittedBindingCount = 0;
            ErrorMessage = ex.Message;
        }

        NotifyExportStateChanged();
    }

    private void NotifyExportStateChanged()
    {
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanShare));
        OnPropertyChanged(nameof(IsTooLargeToShare));
        OnPropertyChanged(nameof(ShareTooLargeWarning));
    }

    public void SaveExportToFile(string path)
    {
        ClearMessages();
        if (_exportBytes.Length == 0)
        {
            ErrorMessage = BackupErrorException.FormatMessage(BackupErrorCode.EmptySelection);
            return;
        }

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
            BackupDiagnostics.Log(_operationId, _kind, "export", _targetModel, "save", "ok", bytes: _exportBytes.Length);
            StatusMessage = AppLocalization.Get("Backup_ExportSaved");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Error("Failed to save backup file.", ex, nameof(BackupDialogViewModel));
            BackupDiagnostics.Log(_operationId, _kind, "export", _targetModel, "save", "failed", reason: "save_failed");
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
        BackupDiagnostics.Log(_operationId, _kind, "export", _targetModel, "clipboard", "ok", bytes: _exportBytes.Length);
        StatusMessage = AppLocalization.Get("Backup_Copied");
    }

    public void MarkShareOpened()
    {
        ErrorMessage = string.Empty;
        BackupDiagnostics.Log(_operationId, _kind, "share", _targetModel, "open_discussions", "ok", bytes: _exportBytes.Length);
        StatusMessage = AppLocalization.Get("Backup_Share_Opened");
    }

    public void MarkClipboardError()
    {
        StatusMessage = string.Empty;
        BackupDiagnostics.Log(_operationId, _kind, IsShareMode ? "share" : "export", _targetModel, "clipboard", "failed", reason: "clipboard_failed");
        ErrorMessage = BackupErrorException.FormatMessage(BackupErrorCode.Clipboard);
    }

    public void LoadFromFile(string path)
    {
        ClearImportState();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > SettingsBackupConstants.ByteLimit)
            {
                BackupDiagnostics.Log(_operationId, _kind, "import", _targetModel, "read", "failed", reason: "too_large");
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
            BackupDiagnostics.Log(_operationId, _kind, "import", _targetModel, "read", "failed", reason: "read_failed");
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
            BackupDiagnostics.Log(_operationId, _kind, "import", _targetModel, "parse", "failed", reason: ex.Code.ToLogReason());
            ErrorMessage = ex.Message;
        }
    }

    public void AnalyzeBytes(byte[] data)
    {
        ClearImportState();
        try
        {
            var envelope = SettingsBackupCodec.Decode(data, _kind, _targetModel);
            _decodedImportEnvelope = envelope;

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

                foreach (var change in merge.BindingChanges)
                {
                    DiffLines.Add(change.SummaryLine);
                }
                OnPropertyChanged(nameof(HasDiffLines));

                PhraseBindingWarningText = merge.ChangedKeys.Count > 0
                    ? AppLocalization.Format("Backup_Import_PhraseBindingWarning", merge.ChangedKeys.Count)
                    : string.Empty;

                BackupDiagnostics.Log(_operationId, _kind, "import", _targetModel, "preview", "ok", bytes: data.Length);
            }
            else if (_kind == BackupKind.Mappings && _configService != null && _targetDevice != null)
            {
                var scopeDescriptors = MappingBackupCodec.InspectImportScopes(_targetDevice, envelope);
                _suppressScopeCallbacks = true;
                try
                {
                    foreach (var desc in scopeDescriptors)
                    {
                        ImportScopeOptions.Add(new BackupScopeOptionViewModel(desc, showActionTag: true, ReplanMappingImport));
                    }
                }
                finally
                {
                    _suppressScopeCallbacks = false;
                }
                OnPropertyChanged(nameof(ShowImportScopeSelector));
                ReplanMappingImport();
                if (_pendingMappingPlan != null)
                {
                    BackupDiagnostics.Log(_operationId, _kind, "import", _targetModel, "preview", "ok", bytes: data.Length, scopes: _pendingMappingPlan.ScopeCount);
                }
            }
            OnPropertyChanged(nameof(CanConfirmImport));
        }
        catch (BackupErrorException ex)
        {
            BackupDiagnostics.Log(_operationId, _kind, "import", _targetModel, "decode", "failed", bytes: data.Length, reason: ex.Code.ToLogReason());
            ErrorMessage = ex.Message;
        }
    }

    private void ReplanMappingImport()
    {
        if (_suppressScopeCallbacks || _kind != BackupKind.Mappings || _decodedImportEnvelope == null || _configService == null || _targetDevice == null)
        {
            return;
        }

        ErrorMessage = string.Empty;
        StatusMessage = string.Empty;
        _pendingMappingPlan = null;
        PreviewSummary = string.Empty;
        PreviewDetail = string.Empty;
        DiffLines.Clear();
        OnPropertyChanged(nameof(HasDiffLines));

        var selectedIds = ImportScopeOptions
            .Where(s => s.IsSelected)
            .Select(s => s.ScopeId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (selectedIds.Count == 0)
        {
            ErrorMessage = BackupErrorException.FormatMessage(BackupErrorCode.EmptySelection);
            OnPropertyChanged(nameof(CanConfirmImport));
            return;
        }

        try
        {
            var installed = _getInstalledApps();
            var plan = MappingBackupCodec.PlanImport(
                _targetDevice,
                _configService.Current.CustomApplications,
                _decodedImportEnvelope,
                installed,
                selectedIds);
            _pendingMappingPlan = plan;
            PreviewSummary = AppLocalization.Format(
                "Backup_Preview_Mappings_Impact",
                plan.ReplacedScopeCount,
                plan.CreatedScopeCount,
                plan.ChangedBindingCount);
            PreviewDetail = (plan.ReplaceGlobal, plan.AppScopeCount > 0) switch
            {
                (true, true) => AppLocalization.Get("Backup_Import_MappingsReplaceNote"),
                (true, false) => AppLocalization.Get("Backup_Import_MappingsReplaceGlobalOnlyNote"),
                (false, _) => AppLocalization.Get("Backup_Import_MappingsReplaceAppOnlyNote")
            };
            foreach (var diff in plan.DiffItems)
            {
                DiffLines.Add(diff.SummaryLine);
            }
            OnPropertyChanged(nameof(HasDiffLines));
        }
        catch (BackupErrorException ex)
        {
            BackupDiagnostics.Log(_operationId, _kind, "import", _targetModel, "preview", "failed", reason: ex.Code.ToLogReason());
            ErrorMessage = ex.Message;
        }

        OnPropertyChanged(nameof(CanConfirmImport));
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
                BackupDiagnostics.Log(_operationId, _kind, "import", _targetModel, "apply", "ok");
                StatusMessage = AppLocalization.Get("Backup_ImportSuccess");
                return true;
            }
            if (_kind == BackupKind.Mappings && _configService != null && _targetDevice != null && _pendingMappingPlan != null)
            {
                MappingBackupCodec.ApplyImport(_configService, _targetDevice, _pendingMappingPlan, _operationId);
                ImportSucceeded = true;
                StatusMessage = AppLocalization.Get("Backup_ImportSuccess");
                return true;
            }
            return false;
        }
        catch (BackupErrorException ex)
        {
            BackupDiagnostics.Log(_operationId, _kind, "import", _targetModel, "apply", "failed", reason: ex.Code.ToLogReason());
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
        _decodedImportEnvelope = null;
        _pendingPhraseMerge = null;
        _pendingMappingPlan = null;
        ImportScopeOptions.Clear();
        DiffLines.Clear();
        PreviewSummary = string.Empty;
        PreviewDetail = string.Empty;
        PhraseBindingWarningText = string.Empty;
        OnPropertyChanged(nameof(ShowImportScopeSelector));
        OnPropertyChanged(nameof(HasDiffLines));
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
