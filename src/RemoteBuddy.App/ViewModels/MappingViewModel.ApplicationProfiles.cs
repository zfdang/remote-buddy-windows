// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RemoteBuddy.App.Services;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.ViewModels;

public sealed record MappingApplicationScope(string Label, ApplicationButtonProfile? Profile);

public partial class MappingViewModel
{
    // Replaced as a whole (not Clear/Add) so the ComboBox TwoWay SelectedItem
    // binding never observes an empty intermediate collection.
    [ObservableProperty]
    private ObservableCollection<MappingApplicationScope> _applicationScopes = new();

    [ObservableProperty]
    private ObservableCollection<InstalledApplication> _availableApplications = new();

    private bool _applicationsLoaded;
    private long _availableApplicationsLoadGeneration;

    /// <summary>
    /// Lazily populates the application dropdown. Called when the mapping page
    /// is first shown, never from the ViewModel constructor, because enumeration
    /// scans packages, manifests, registry and running processes synchronously.
    /// </summary>
    public void EnsureApplicationsLoaded()
    {
        if (_applicationsLoaded) return;
        _applicationsLoaded = true;
        RefreshAvailableApplications();
    }

    /// <summary>
    /// Drops UI-only installed-application caches when the app is idle in the system tray.
    /// Reopening the Mapping page transparently reloads them via <see cref="EnsureApplicationsLoaded"/>.
    /// </summary>
    public void ReleaseUiCaches()
    {
        Interlocked.Increment(ref _availableApplicationsLoadGeneration);
        CloseEditor();
        _applicationsLoaded = false;
        SelectedInstalledApplication = null;
        SelectedCustomApplicationCandidate = null;
        if (AvailableApplications.Count > 0)
        {
            AvailableApplications = new ObservableCollection<InstalledApplication>();
        }
        InstalledApplicationCatalog.ClearCache();
    }

    [ObservableProperty]
    private MappingApplicationScope? _selectedApplicationScope;

    [ObservableProperty]
    private InstalledApplication? _selectedInstalledApplication;

    [ObservableProperty]
    private InstalledApplication? _selectedCustomApplicationCandidate;

    public void RefreshAvailableApplications(bool forceRefresh = false)
    {
        string? previous = SelectedInstalledApplication?.ExecutablePath;
        string? previousCustom = SelectedCustomApplicationCandidate?.ExecutablePath;

        if (System.Windows.Application.Current?.Dispatcher is not { } dispatcher)
        {
            ApplyAvailableApplications(
                InstalledApplicationCatalog.GetInstalledApplications(forceRefresh),
                previous,
                previousCustom);
            return;
        }

        if (AvailableApplications.Count == 0)
        {
            var placeholder = new InstalledApplication(
                AppLocalization.Get("Mapping_AppCandidate_Placeholder"),
                string.Empty,
                string.Empty);
            AvailableApplications = new ObservableCollection<InstalledApplication>([placeholder]);
            SelectedInstalledApplication = placeholder;
            SelectedCustomApplicationCandidate = placeholder;
        }

        if (!forceRefresh && InstalledApplicationCatalog.TryGetCachedApplications(out var cached))
        {
            ApplyAvailableApplications(cached, previous, previousCustom);
            return;
        }

        long loadGen = Interlocked.Increment(ref _availableApplicationsLoadGeneration);
        _ = Task.Run(() =>
        {
            IReadOnlyList<InstalledApplication> discovered;
            try
            {
                discovered = InstalledApplicationCatalog.GetInstalledApplications(forceRefresh);
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Background installed application scan failed: {ex.Message}", "MappingViewModel");
                return;
            }

            if (dispatcher.HasShutdownStarted) return;
            dispatcher.BeginInvoke(() =>
            {
                if (loadGen != Volatile.Read(ref _availableApplicationsLoadGeneration)) return;
                string? currentSelected = SelectedInstalledApplication?.ExecutablePath;
                string? currentCustom = SelectedCustomApplicationCandidate?.ExecutablePath;
                ApplyAvailableApplications(
                    discovered,
                    string.IsNullOrEmpty(currentSelected) ? previous : currentSelected,
                    string.IsNullOrEmpty(currentCustom) ? previousCustom : currentCustom);
            });
        });
    }

    private void ApplyAvailableApplications(
        IReadOnlyList<InstalledApplication> discovered,
        string? previous,
        string? previousCustom)
    {
        // Build the full list first, then replace the collection in one shot so
        // hundreds of entries do not raise hundreds of CollectionChanged events.
        var items = new List<InstalledApplication>
        {
            new(AppLocalization.Get("Mapping_AppCandidate_Placeholder"), string.Empty, string.Empty)
        };
        items.AddRange(discovered);
        AvailableApplications = new ObservableCollection<InstalledApplication>(items);

        SelectedInstalledApplication = AvailableApplications.FirstOrDefault(app =>
            !string.IsNullOrEmpty(previous) && string.Equals(app.ExecutablePath, previous, StringComparison.OrdinalIgnoreCase))
            ?? AvailableApplications[0];
        SelectedCustomApplicationCandidate = AvailableApplications.FirstOrDefault(app =>
            !string.IsNullOrEmpty(previousCustom) && string.Equals(app.ExecutablePath, previousCustom, StringComparison.OrdinalIgnoreCase))
            ?? AvailableApplications[0];
    }

    private void RefreshAvailableApplicationPlaceholder()
    {
        if (AvailableApplications.Count == 0) return;

        bool wasPlaceholderSelected = ReferenceEquals(SelectedInstalledApplication, AvailableApplications[0]) ||
            string.IsNullOrEmpty(SelectedInstalledApplication?.ExecutablePath);
        bool wasCustomPlaceholderSelected = ReferenceEquals(SelectedCustomApplicationCandidate, AvailableApplications[0]) ||
            string.IsNullOrEmpty(SelectedCustomApplicationCandidate?.ExecutablePath);

        var placeholder = new InstalledApplication(
            AppLocalization.Get("Mapping_AppCandidate_Placeholder"),
            string.Empty,
            string.Empty);
        AvailableApplications[0] = placeholder;
        if (wasPlaceholderSelected) SelectedInstalledApplication = placeholder;
        if (wasCustomPlaceholderSelected) SelectedCustomApplicationCandidate = placeholder;
    }

    [RelayCommand]
    public void AddSelectedApplication()
    {
        if (SelectedInstalledApplication is { ExecutablePath: { Length: > 0 } path } app)
            AddApplicationMapping(path, app.PackageFamilyName);
    }

    [RelayCommand]
    public void AddSelectedCustomApplication()
    {
        if (SelectedCustomApplicationCandidate is { ExecutablePath: { Length: > 0 } path } application)
            AddCustomApplication(path, application.ApplicationUserModelId, application.DisplayName);
    }

    [RelayCommand]
    public void RefreshApplications() => RefreshAvailableApplications(forceRefresh: true);

    private bool _refreshingApplicationScopes;
    private ApplicationButtonProfile? ActiveApplicationProfile => SelectedApplicationScope?.Profile;
    public bool IsApplicationMapping => ActiveApplicationProfile != null;

    public bool ShowEditorOverrideBadge => EditingButton is { } button && ShowsGlobalOverrideBadge(button);

    internal bool ShowsGlobalOverrideBadge(RemoteButton button)
    {
        if (IsApplicationMapping || SelectedDevice is not { } device) return false;
        var inherited = device.Mappings?.FirstOrDefault(mapping => mapping.Button == button)
            ?? new ButtonMapping { Button = button };
        foreach (var profile in device.ApplicationButtonProfiles)
        {
            var resolved = profile.Resolve(inherited);
            if (ReferenceEquals(resolved, inherited)) continue;
            if (Differs(ButtonTrigger.SingleClick) ||
                (!IsSingleClickOnlyButton(button) && (Differs(ButtonTrigger.DoubleClick) || Differs(ButtonTrigger.LongPress))))
                return true;

            bool Differs(ButtonTrigger trigger) =>
                !resolved.GetEffectiveAction(trigger).Equals(inherited.GetEffectiveAction(trigger));
        }
        return false;
    }

    internal bool DiffersFromDefaultMapping(RemoteButton button, ButtonTrigger trigger)
    {
        if (SelectedDevice is not { } device || ActiveApplicationProfile is not { } profile) return false;

        var inherited = device.Mappings?.FirstOrDefault(mapping => mapping.Button == button)
            ?? new ButtonMapping { Button = button };
        var resolved = profile.Resolve(inherited);
        var action = resolved.GetEffectiveAction(trigger);
        var baseAction = inherited.GetEffectiveAction(trigger);
        return !action.Equals(baseAction) ||
            (action.Action == ButtonAction.RepeatSingleClick &&
             !resolved.GetEffectiveAction(ButtonTrigger.SingleClick).Equals(inherited.GetEffectiveAction(ButtonTrigger.SingleClick)));
    }
    public string RestoreEditingActionLabel => AppLocalization.Get(IsApplicationMapping ? "Mapping_RestoreInherit" : "Mapping_RestoreDefault");
    public string? ApplicationMappingPath => ActiveApplicationProfile?.ExecutablePath;

    public string? ApplicationMappingIdentity => ActiveApplicationProfile is not { } profile
        ? null
        : string.IsNullOrEmpty(profile.PackageFamilyName)
            ? profile.ExecutablePath
            : $"{profile.ExecutablePath}\nPackageFamilyName: {profile.PackageFamilyName}";
    partial void OnSelectedApplicationScopeChanged(MappingApplicationScope? value)
    {
        if (IsShortcutWheelEditing && value?.Profile != null)
        {
            // The shortcut wheel is global to the remote; an application scope cannot be selected while editing it.
            _refreshingApplicationScopes = true;
            try
            {
                SelectedApplicationScope = ApplicationScopes.FirstOrDefault();
            }
            finally
            {
                _refreshingApplicationScopes = false;
            }
            return;
        }
        if (!_refreshingApplicationScopes)
        {
            _edit = null;
            NotifyApplicationScopeChanged();
            LoadMappings();
            if (EditingButton is { } key && EditingTrigger is { } trigger)
                BeginEdit(key, trigger);
        }
    }

    private void NotifyApplicationScopeChanged()
    {
        OnPropertyChanged(nameof(DetailScope));
        OnPropertyChanged(nameof(IsApplicationMapping));
        OnPropertyChanged(nameof(ApplicationMappingPath));
        OnPropertyChanged(nameof(ApplicationMappingIdentity));
        OnPropertyChanged(nameof(RestoreEditingActionLabel));
        OnPropertyChanged(nameof(CanRestoreEditingDefault));
    }

    private void RefreshApplicationScopes(ApplicationButtonProfile? selected = null)
    {
        _refreshingApplicationScopes = true;
        try
        {
            var scopes = new List<MappingApplicationScope>
            {
                new(AppLocalization.Get("Mapping_AppScope_All"), null)
            };
            foreach (var profile in SelectedDevice?.ApplicationButtonProfiles ?? [])
            {
                string name = Path.GetFileNameWithoutExtension(profile.ExecutablePath);
                scopes.Add(new(name, profile));
            }

            ApplicationScopes = new ObservableCollection<MappingApplicationScope>(scopes);
            SelectedApplicationScope = ApplicationScopes.FirstOrDefault(scope => ReferenceEquals(scope.Profile, selected))
                ?? ApplicationScopes[0];
        }
        finally
        {
            _refreshingApplicationScopes = false;
        }
        NotifyApplicationScopeChanged();
    }

    public void AddApplicationMapping(string executablePath, string? packageFamilyName = null)
    {
        // A packaged app's exe lives under WindowsApps, which a standard user
        // cannot stat; File.Exists would silently reject a perfectly valid
        // selection. Rely on the .exe extension and the catalog/PFN instead.
        if (SelectedDevice is not { } device ||
            !string.Equals(Path.GetExtension(executablePath), ".exe", StringComparison.OrdinalIgnoreCase)) return;

        string path = Path.GetFullPath(executablePath);
        string? familyName = packageFamilyName ?? InstalledApplicationCatalog.TryGetPackageFamilyName(path);
        AppLogger.Info(
            $"Adding app mapping: exe={path}, pfn={familyName ?? "<none>"}, suppliedPfn={packageFamilyName ?? "<none>"}",
            "KeyMapping");

        var profile = device.ApplicationButtonProfiles
            .FirstOrDefault(candidate => candidate.Matches(path, familyName));
        if (profile == null)
        {
            profile = new ApplicationButtonProfile { ExecutablePath = path, PackageFamilyName = familyName };
            var added = profile;
            _config.Update(_ => device.ApplicationButtonProfiles = [.. device.ApplicationButtonProfiles, added]);
        }
        else if (string.IsNullOrEmpty(profile.PackageFamilyName) && !string.IsNullOrEmpty(familyName))
        {
            // Upgrade an existing path-based profile (or one created by manual browse).
            _config.Update(_ => profile.PackageFamilyName = familyName);
        }

        CloseEditor();
        RefreshApplicationScopes(profile);
        LoadMappings();
    }

    public void RemoveApplicationMapping()
    {
        if (SelectedDevice is not { } device || ActiveApplicationProfile is not { } profile) return;
        _config.Update(_ => device.ApplicationButtonProfiles = device.ApplicationButtonProfiles
            .Where(candidate => !ReferenceEquals(candidate, profile)).ToList());
        MappingsChanged?.Invoke();
        CloseEditor();
        RefreshApplicationScopes();
        LoadMappings();
    }

    private void SaveApplicationMapping(RemoteDevice device, ApplicationButtonProfile profile, ButtonMapping edited)
    {
        if (!_config.Current.Devices.Contains(device) || !device.ApplicationButtonProfiles.Contains(profile)) return;
        var inherited = device.ResolveButtonMapping(edited.Button, null) ?? new ButtonMapping { Button = edited.Button };
        _config.Update(_ => profile.SaveButton(inherited, edited));
        MappingsChanged?.Invoke();
        if (!ReferenceEquals(SelectedDevice, device) || !ReferenceEquals(ActiveApplicationProfile, profile)) return;
        MappingRevision++;
        OnPropertyChanged(nameof(MappingRevision));
        OnPropertyChanged(nameof(GestureTabs));
        OnPropertyChanged(nameof(CanRestoreEditingDefault));
        CanvasStateChanged?.Invoke();
    }
}
