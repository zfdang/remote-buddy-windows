// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.App.ViewModels;

public sealed record ReleaseNoteSectionItem(string Header, string Notes, bool ShowHeader);

public partial class AboutViewModel
{
    private enum UpdateCheckState
    {
        None,
        Checking,
        NoVersion,
        NewerThanGitHub,
        NewerThanWebsite,
        UpToDate,
        Failed
    }

    private enum UpdateErrorState
    {
        None,
        Cancelled,
        InstallFailed
    }

    private readonly Func<CancellationToken, Task<WindowsRelease>> _fetchRelease;
    private readonly Func<WindowsRelease, IProgress<double>, CancellationToken, Task>? _applyUpdate;
    private CancellationTokenSource? _updateDownload;
    private CancellationTokenSource? _updateCheck;
    private bool _updatePageActive;
    private bool _receiveUpdateNotifications;
    private UpdateCheckState _updateCheckState;
    private UpdateErrorState _updateErrorState;

    public bool ReceiveUpdateNotifications
    {
        get => _receiveUpdateNotifications;
        set
        {
            if (!SetProperty(ref _receiveUpdateNotifications, value)) return;

            _config?.Update(cfg => cfg.ReceiveUpdateNotifications = value);
            if (!value) HasUpdateBadge = false;
            ResetUpdateCheck();
            if (_updatePageActive) _ = CheckForUpdateReminderAsync();
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CheckUpdatesButtonText))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    private bool _isCheckingForUpdates;

    public string CheckUpdatesButtonText => IsCheckingForUpdates
        ? AppLocalization.Get("About_Update_Checking")
        : AppLocalization.Get("About_CheckUpdates");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanInstallUpdate))]
    [NotifyCanExecuteChangedFor(nameof(CheckForUpdatesCommand))]
    [NotifyCanExecuteChangedFor(nameof(InstallUpdateCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelUpdateCommand))]
    private bool _isInstallingUpdate;

    [ObservableProperty]
    private double _updateDownloadProgress;

    [ObservableProperty]
    private string _updateProgressText = string.Empty;

    [ObservableProperty]
    private string _updateErrorText = string.Empty;

    public bool CanInstallUpdate => AvailableRelease is { CanInstall: true } && _applyUpdate is not null && !IsInstallingUpdate;

    [ObservableProperty]
    private string _updateStatus = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateBadgeDescription))]
    private bool _hasUpdateBadge;

    public string UpdateBadgeDescription => HasUpdateBadge ? AppLocalization.Get("About_Update_Badge") : string.Empty;

    private WindowsRelease? _availableRelease;
    internal WindowsRelease? AvailableRelease
    {
        get => _availableRelease;
        private set
        {
            if (!SetProperty(ref _availableRelease, value)) return;
            OnPropertyChanged(nameof(AvailableVersionText));
            OnPropertyChanged(nameof(AvailablePackageText));
            OnPropertyChanged(nameof(AvailableReleaseNotes));
            OnPropertyChanged(nameof(HasAvailableReleaseNotes));
            OnPropertyChanged(nameof(AvailableReleaseNotesCountText));
            OnPropertyChanged(nameof(AvailableChangelogUrl));
            OnPropertyChanged(nameof(HasAvailableRelease));
            OnPropertyChanged(nameof(CanInstallUpdate));
            InstallUpdateCommand.NotifyCanExecuteChanged();
        }
    }

    public bool HasAvailableRelease => AvailableRelease != null;

    public string AvailableVersionText => AvailableRelease is { } release
        ? AppLocalization.Format(
            "About_Update_Available",
            AppLocalization.Get(release.FromGitHub ? "About_Update_Source_GitHub" : "About_Update_Source_Website"),
            release.Tag)
        : string.Empty;

    public string AvailablePackageText => AvailableRelease is { } release
        ? release.PublishedAt is { } publishedAt
            ? $"{release.PackageDescription} · {publishedAt.ToLocalTime():yyyy-MM-dd}"
            : release.PackageDescription
        : string.Empty;

    public IReadOnlyList<ReleaseNoteSectionItem> AvailableReleaseNotes
    {
        get
        {
            if (AvailableRelease is not { } release)
                return Array.Empty<ReleaseNoteSectionItem>();

            var sections = release.GetReleaseNotesSections(AppVersion);
            if (sections.Count == 0)
                return Array.Empty<ReleaseNoteSectionItem>();

            bool showHeaders = sections.Count > 1;
            return sections.Select(section =>
            {
                string header = section.PublishedAt is { } date
                    ? $"{section.Tag} ({date.ToLocalTime():yyyy-MM-dd})"
                    : section.Tag;
                return new ReleaseNoteSectionItem(header, section.Notes, showHeaders);
            }).ToList();
        }
    }

    public bool HasAvailableReleaseNotes => AvailableReleaseNotes.Count > 0;

    public string AvailableReleaseNotesCountText => AvailableReleaseNotes.Count > 1
        ? AppLocalization.Format("About_Update_ReleaseNotesCount", AvailableReleaseNotes.Count)
        : string.Empty;

    public string AvailableChangelogUrl => AvailableRelease?.GetChangelogUrl(AppVersion) ?? string.Empty;

    internal Task SetUpdatePageActiveAsync(bool active)
    {
        if (_updatePageActive == active) return Task.CompletedTask;
        _updatePageActive = active;
        ResetUpdateCheck();
        return active && !IsInstallingUpdate ? CheckForUpdateReminderAsync() : Task.CompletedTask;
    }

    internal Task CheckForUpdateReminderAsync() =>
        ReceiveUpdateNotifications ? QueryReleaseAsync(manual: false) : Task.CompletedTask;

    internal void ResetUpdateCheck()
    {
        var pending = _updateCheck;
        _updateCheck = null;
        pending?.Cancel();
        IsCheckingForUpdates = false;
        if (!IsInstallingUpdate)
            AvailableRelease = null;
        SetUpdateState(UpdateCheckState.None, showStatus: false);
    }

    internal void CancelPendingUpdate() => _updateDownload?.Cancel();

    private bool CanCheckForUpdates() => !IsCheckingForUpdates && !IsInstallingUpdate;

    [RelayCommand(CanExecute = nameof(CanCheckForUpdates))]
    private Task CheckForUpdatesAsync() => QueryReleaseAsync(manual: true);

    private void SetUpdateState(UpdateCheckState state, bool showStatus)
    {
        _updateCheckState = showStatus ? state : UpdateCheckState.None;
        UpdateStatus = showStatus ? FormatUpdateState(state) : string.Empty;
    }

    private static string FormatUpdateState(UpdateCheckState state) => state switch
    {
        UpdateCheckState.Checking => AppLocalization.Get("About_Update_Checking"),
        UpdateCheckState.NoVersion => AppLocalization.Get("About_Update_NoVersion"),
        UpdateCheckState.NewerThanGitHub => AppLocalization.Get("About_Update_NewerThanGitHub"),
        UpdateCheckState.NewerThanWebsite => AppLocalization.Get("About_Update_NewerThanWebsite"),
        UpdateCheckState.UpToDate => AppLocalization.Get("About_Update_UpToDate"),
        UpdateCheckState.Failed => AppLocalization.Get("About_Update_Failed"),
        _ => string.Empty
    };

    private void SetUpdateError(UpdateErrorState state)
    {
        _updateErrorState = state;
        UpdateErrorText = FormatUpdateError(state);
    }

    private static string FormatUpdateError(UpdateErrorState state) => state switch
    {
        UpdateErrorState.Cancelled => AppLocalization.Get("About_Update_Cancelled"),
        UpdateErrorState.InstallFailed => AppLocalization.Get("About_Update_InstallFailed"),
        _ => string.Empty
    };

    private async Task QueryReleaseAsync(bool manual)
    {
        if (_updateCheck != null || IsInstallingUpdate) return;

        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        _updateCheck = request;
        IsCheckingForUpdates = true;
        AvailableRelease = null;
        SetUpdateState(UpdateCheckState.Checking, showStatus: manual);

        try
        {
            var latest = await _fetchRelease(request.Token);
            if (!ReferenceEquals(_updateCheck, request)) return;

            if (WindowsRelease.ParseVersion(AppVersion) is not { } installed)
            {
                HasUpdateBadge = false;
                SetUpdateState(UpdateCheckState.NoVersion, showStatus: manual);
                return;
            }

            int comparison = latest.Version.CompareTo(installed);
            HasUpdateBadge = comparison > 0;
            if (comparison > 0)
            {
                AvailableRelease = latest;
            }
            var state = comparison switch
            {
                < 0 => latest.FromGitHub ? UpdateCheckState.NewerThanGitHub : UpdateCheckState.NewerThanWebsite,
                0 => UpdateCheckState.UpToDate,
                _ => UpdateCheckState.None
            };
            SetUpdateState(state, showStatus: manual && state != UpdateCheckState.None);
        }
        catch (Exception error)
        {
            if (!ReferenceEquals(_updateCheck, request)) return;

            AppLogger.Warn($"Could not check for a Windows release: {error.Message}", "AboutViewModel");
            SetUpdateState(UpdateCheckState.Failed, showStatus: manual);
        }
        finally
        {
            if (ReferenceEquals(_updateCheck, request))
            {
                _updateCheck = null;
                IsCheckingForUpdates = false;
            }
        }
    }

    [RelayCommand]
    private void OpenUpdateDownload()
    {
        if (AvailableRelease is { } release) OpenUrl(release.DownloadPage);
    }

    [RelayCommand]
    private void OpenUpdateChangelog()
    {
        if (!string.IsNullOrEmpty(AvailableChangelogUrl)) OpenUrl(AvailableChangelogUrl);
    }

    private bool CanCancelUpdate() => IsInstallingUpdate;

    [RelayCommand(CanExecute = nameof(CanInstallUpdate))]
    private async Task InstallUpdateAsync()
    {
        if (AvailableRelease is not { CanInstall: true } release || _applyUpdate is null || IsInstallingUpdate) return;

        SetUpdateError(UpdateErrorState.None);
        using var download = new CancellationTokenSource();
        _updateDownload = download;
        IsInstallingUpdate = true;
        UpdateDownloadProgress = 0;
        UpdateProgressText = AppLocalization.Get("About_Update_Preparing");
        var progress = new Progress<double>(p =>
        {
            if (!ReferenceEquals(_updateDownload, download)) return;
            UpdateDownloadProgress = p;
            UpdateProgressText = AppLocalization.Format("About_Update_Downloading", (int)Math.Clamp(Math.Round(p), 0, 100));
        });

        try
        {
            // The running instance exits as soon as the verified worker has been launched.
            await _applyUpdate(release, progress, download.Token);
        }
        catch (OperationCanceledException)
        {
            SetUpdateError(UpdateErrorState.Cancelled);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"In-app update could not be started: {ex.Message}", "AboutViewModel");
            SetUpdateError(UpdateErrorState.InstallFailed);
        }
        finally
        {
            if (ReferenceEquals(_updateDownload, download))
            {
                _updateDownload = null;
                IsInstallingUpdate = false;
                UpdateProgressText = string.Empty;
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancelUpdate))]
    private void CancelUpdate() => _updateDownload?.Cancel();
}
