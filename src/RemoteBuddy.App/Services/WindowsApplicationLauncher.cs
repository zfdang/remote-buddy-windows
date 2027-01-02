// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Integrations;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Core.Models;

namespace RemoteBuddy.App.Services;

internal static class WindowsApplicationLauncher
{
    private const int SwShow = 5;
    private const int SwRestore = 9;
    private const uint AsfwAny = 0xFFFFFFFF;
    private const uint GwOwner = 4;
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int PostLaunchActivationAttempts = 15;
    private const int PostLaunchActivationIntervalMs = 100;

    private static readonly object PostLaunchLock = new();
    private static CancellationTokenSource? _postLaunchActivationCts;

    private sealed record PresetSpec(
        string[] ProcessNames,
        AppLaunchTarget[] LaunchTargets,
        string? UriFallback = null);

    private static PresetSpec SingleTarget(
        string[] processNames,
        string[] exeNames,
        string[] candidatePaths,
        string[]? startMenuKeywords = null,
        string? uriFallback = null) =>
        new(
            processNames,
            [new AppLaunchTarget(processNames, exeNames, candidatePaths, startMenuKeywords)],
            uriFallback);

    private static readonly IReadOnlyDictionary<PresetApplication, PresetSpec> PresetSpecs = BuildPresetSpecs();

    private static Dictionary<PresetApplication, PresetSpec> BuildPresetSpecs()
    {
        var specs = new Dictionary<PresetApplication, PresetSpec>
        {
            [PresetApplication.RemoteBuddy] = SingleTarget(["RemoteBuddy.App"], ["RemoteBuddy.App.exe"], []),
            [PresetApplication.WeCom] = SingleTarget(
                ["WXWork"],
                ["WXWork.exe"],
                [
                    @"%ProgramFiles%\WXWork\WXWork.exe",
                    @"%ProgramFiles(x86)%\WXWork\WXWork.exe"
                ],
                ["WeCom", "企业微信", "WXWork"]),
            [PresetApplication.Feishu] = SingleTarget(
                ["Feishu", "Lark"],
                ["Feishu.exe", "Lark.exe"],
                [
                    @"%LocalAppData%\Programs\Feishu\Feishu.exe",
                    @"%ProgramFiles%\Feishu\Feishu.exe",
                    @"%LocalAppData%\Programs\Lark\Lark.exe"
                ],
                ["Feishu", "飞书", "Lark"]),
            [PresetApplication.DingTalk] = SingleTarget(
                ["DingTalk"],
                ["DingtalkLauncher.exe", "DingTalk.exe"],
                [
                    @"%ProgramFiles(x86)%\DingDing\DingtalkLauncher.exe",
                    @"%ProgramFiles%\DingDing\DingtalkLauncher.exe"
                ],
                ["DingTalk", "钉钉"]),
            [PresetApplication.Slack] = SingleTarget(
                ["slack"],
                ["slack.exe"],
                [
                    @"%LocalAppData%\slack\slack.exe",
                    @"%ProgramFiles%\Slack\slack.exe"
                ]),
            [PresetApplication.Cursor] = SingleTarget(
                ["Cursor"],
                ["Cursor.exe"],
                [
                    @"%LocalAppData%\Programs\cursor\Cursor.exe",
                    @"%ProgramFiles%\Cursor\Cursor.exe"
                ]),
            [PresetApplication.VSCode] = SingleTarget(
                ["Code"],
                ["Code.exe"],
                [
                    @"%LocalAppData%\Programs\Microsoft VS Code\Code.exe",
                    @"%ProgramFiles%\Microsoft VS Code\Code.exe"
                ],
                ["Visual Studio Code"]),
            [PresetApplication.WindowsTerminal] = SingleTarget(
                ["WindowsTerminal"],
                ["wt.exe"],
                [
                    @"%LocalAppData%\Microsoft\WindowsApps\wt.exe"
                ],
                ["Terminal", "终端"]),
            [PresetApplication.Chrome] = SingleTarget(
                ["chrome"],
                ["chrome.exe"],
                [
                    @"%ProgramFiles%\Google\Chrome\Application\chrome.exe",
                    @"%ProgramFiles(x86)%\Google\Chrome\Application\chrome.exe",
                    @"%LocalAppData%\Google\Chrome\Application\chrome.exe"
                ]),
            [PresetApplication.Edge] = SingleTarget(
                ["msedge"],
                ["msedge.exe"],
                [
                    @"%ProgramFiles(x86)%\Microsoft\Edge\Application\msedge.exe",
                    @"%ProgramFiles%\Microsoft\Edge\Application\msedge.exe"
                ]),
            [PresetApplication.NeteaseMusic] = SingleTarget(
                ["cloudmusic"],
                ["cloudmusic.exe"],
                [
                    @"%ProgramFiles(x86)%\Netease\CloudMusic\cloudmusic.exe",
                    @"%ProgramFiles%\Netease\CloudMusic\cloudmusic.exe"
                ],
                ["网易云音乐", "CloudMusic"]),
            [PresetApplication.Spotify] = SingleTarget(
                ["Spotify"],
                ["Spotify.exe"],
                [
                    @"%AppData%\Spotify\Spotify.exe",
                    @"%LocalAppData%\Microsoft\WindowsApps\Spotify.exe"
                ]),
            [PresetApplication.Explorer] = SingleTarget(
                ["explorer"],
                ["explorer.exe"],
                [
                    @"%SystemRoot%\explorer.exe"
                ])
        };

        foreach (var integration in AppIntegrationCatalog.All)
        {
            specs[integration.PresetApplication] = new(
                integration.Launch.ProcessNames.ToArray(),
                integration.Launch.GetEffectiveLaunchTargets().ToArray());
        }

        return specs;
    }

    private static readonly object CacheLock = new();
    private static HashSet<PresetApplication>? _cachedInstalled;
    private static DateTime _cacheTimestampUtc;

    internal static IReadOnlyList<string> GetPresetProcessNames(PresetApplication app) =>
        PresetSpecs.TryGetValue(app, out var spec) ? spec.ProcessNames : [];

    public static IReadOnlySet<PresetApplication> DetectInstalledPresetApplications(bool forceRefresh = false)
    {
        lock (CacheLock)
        {
            if (!forceRefresh && _cachedInstalled != null && (DateTime.UtcNow - _cacheTimestampUtc) < TimeSpan.FromSeconds(30))
            {
                return _cachedInstalled;
            }
        }

        var installed = new HashSet<PresetApplication>
        {
            PresetApplication.RemoteBuddy,
            PresetApplication.Explorer
        };

        foreach (var (app, spec) in PresetSpecs)
        {
            if (installed.Contains(app)) continue;
            if (spec.LaunchTargets.Any(target =>
                    IsAnyProcessRunning(target.ProcessNames.ToArray()) ||
                    ResolveLaunchTarget(app, target, spec.LaunchTargets.Length == 1) != null))
            {
                installed.Add(app);
            }
        }

        lock (CacheLock)
        {
            _cachedInstalled = installed;
            _cacheTimestampUtc = DateTime.UtcNow;
            return _cachedInstalled;
        }
    }

    public static bool LaunchOrActivatePreset(
        PresetApplication app,
        Action? activateRemoteBuddy = null,
        Action<string>? showFailure = null)
    {
        CancelPendingPostLaunchActivation();

        if (app == PresetApplication.RemoteBuddy)
        {
            activateRemoteBuddy?.Invoke();
            return true;
        }

        showFailure ??= reason => ActionFeedback.ReportFailure(AppLocalization.Get("Service_Launch_OpenApp"), reason);
        if (!PresetSpecs.TryGetValue(app, out var spec))
        {
            showFailure(AppLocalization.Get("Service_Launch_PresetConfigUnavailable"));
            return false;
        }

        return LaunchOrActivatePresetTargets(app, spec.LaunchTargets, spec.UriFallback, showFailure: showFailure);
    }

    internal static bool LaunchOrActivatePresetTargets(
        PresetApplication app,
        IReadOnlyList<AppLaunchTarget> targets,
        string? uriFallback = null,
        Func<string[], nint>? findRunningWindow = null,
        Func<nint, bool>? activateWindow = null,
        Func<string, bool>? fileExists = null,
        Func<string, string?>? resolveAppPathRegistry = null,
        Func<IEnumerable<string>>? enumerateStartMenuShortcuts = null,
        Func<string, Action<string>, bool>? openApplicationTarget = null,
        Func<string, Action<string>, bool>? openUrl = null,
        Action<Func<nint>, Func<nint, bool>>? schedulePostLaunchActivation = null,
        Action<string>? showFailure = null)
    {
        showFailure ??= reason => ActionFeedback.ReportFailure(AppLocalization.Get("Service_Launch_OpenApp"), reason);
        Func<string[], nint> findWindow = findRunningWindow ?? (names => FindRunningWindow(names));
        Func<nint, bool> activate = activateWindow ?? ActivateWindow;
        Func<string, bool> exists = fileExists ?? File.Exists;
        Func<string, string?> resolveAppPath = resolveAppPathRegistry
            ?? (exeName => TryResolveAppPathRegistry(exeName, out string? path) ? path : null);
        Func<IEnumerable<string>> enumerateShortcuts = enumerateStartMenuShortcuts ?? EnumerateStartMenuShortcuts;
        Func<string, Action<string>, bool> openTarget = openApplicationTarget ?? OpenApplicationTarget;
        Func<string, Action<string>, bool> openFallbackUrl = openUrl ?? OpenUrl;
        Action<Func<nint>, Func<nint, bool>> schedulePostLaunch = schedulePostLaunchActivation
            ?? ((find, act) => SchedulePostLaunchActivation(find, act));

        bool isSingleTarget = targets.Count == 1;
        foreach (var target in targets)
        {
            string[] processNames = target.ProcessNames.ToArray();
            nint runningWindow = findWindow(processNames);
            if (runningWindow != 0)
            {
                if (!activate(runningWindow))
                {
                    showFailure(AppLocalization.Get("Service_Launch_FocusAppFailed"));
                    return false;
                }
                return true;
            }

            string? launchTarget = ResolveLaunchTarget(
                app, target, isSingleTarget, exists, resolveAppPath, enumerateShortcuts);
            if (!string.IsNullOrWhiteSpace(launchTarget))
            {
                if (!openTarget(launchTarget, showFailure))
                {
                    return false;
                }

                schedulePostLaunch(() => findWindow(processNames), activate);
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(uriFallback))
        {
            return openFallbackUrl(uriFallback, showFailure);
        }

        AppLogger.Warn($"Preset application not found: {app}", "WindowsApplicationLauncher");
        showFailure(AppLocalization.Format("Service_Launch_PresetNotFound", app));
        return false;
    }

    public static bool LaunchOrActivateCustom(
        CustomApplicationProfile? profile,
        Action<string>? showFailure = null) =>
        LaunchOrActivateCustom(profile, arguments: null, showFailure);

    internal static IReadOnlyList<AppLaunchTarget> ResolveIntegrationEntryLaunchTargets(
        AppIntegrationEntry entry,
        bool strictRecordedTarget)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.CatalogDefinition == null)
            return [];

        var targets = entry.CatalogDefinition.Launch.GetEffectiveLaunchTargets();
        string targetProcess = CustomApplicationIntegrationPolicy.NormalizeProcessName(entry.CustomFocusTarget?.TargetProcessName);
        if (!string.IsNullOrEmpty(targetProcess))
        {
            var matchedTarget = targets.FirstOrDefault(t =>
                t.ProcessNames.Any(p => string.Equals(
                    CustomApplicationIntegrationPolicy.NormalizeProcessName(p),
                    targetProcess,
                    StringComparison.OrdinalIgnoreCase)));
            if (matchedTarget != null)
            {
                return strictRecordedTarget
                    ? [matchedTarget]
                    : [matchedTarget, .. targets.Where(t => !ReferenceEquals(t, matchedTarget))];
            }
        }

        return targets;
    }

    internal static bool LaunchOrActivateIntegrationEntry(
        AppIntegrationEntry entry,
        bool strictRecordedTarget = false,
        Action<string>? showFailure = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.CatalogDefinition != null)
        {
            var targets = ResolveIntegrationEntryLaunchTargets(entry, strictRecordedTarget);
            CancelPendingPostLaunchActivation();
            return LaunchOrActivatePresetTargets(
                entry.CatalogDefinition.PresetApplication,
                targets,
                showFailure: showFailure);
        }
        if (entry.UserIntegration != null)
        {
            return LaunchOrActivateCustomIntegration(entry.UserIntegration, showFailure);
        }
        return false;
    }

    internal static bool LaunchOrActivateCustomIntegration(
        CustomApplicationIntegration integration,
        Action<string>? showFailure = null)
    {
        ArgumentNullException.ThrowIfNull(integration);
        CancelPendingPostLaunchActivation();

        if (OperatingSystem.IsWindows())
        {
            foreach (var (window, windowPid) in EnumerateTopLevelWindows())
            {
                try
                {
                    uint matchPid = ResolveEffectiveProcessId(window, windowPid);
                    string? exePath = ForegroundApplication.ReadExecutablePath(matchPid);
                    string procName = TryReadProcessName(matchPid, exePath);
                    string? pfn = ForegroundApplication.TryReadPackageFamilyName(matchPid);
                    if (integration.MatchesApplication(procName, exePath, pfn) && ActivateWindow(window))
                        return true;
                }
                catch
                {
                    // Ignore inaccessible or exiting processes.
                }
            }
        }

        return LaunchOrActivateCustom(integration.ToApplicationProfile(), showFailure);
    }

    public static bool LaunchOrActivateCustom(
        CustomApplicationProfile? profile,
        string? arguments,
        Action<string>? showFailure = null) =>
        LaunchOrActivateCustom(profile, arguments, OpenApplicationTarget, showFailure);

    internal static bool IsValidPackagedApplicationId(string? appId) =>
        !string.IsNullOrEmpty(appId) && appId.Length <= 130 &&
        appId.Count(c => c == '!') == 1 && !appId.StartsWith('!') && !appId.EndsWith('!') &&
        appId.All(c => char.IsAsciiLetterOrDigit(c) || c is '!' or '.' or '_' or '-');

    internal static bool LaunchOrActivateCustom(
        CustomApplicationProfile? profile,
        Func<string, Action<string>, bool> launch,
        Action<string>? showFailure = null) =>
        LaunchOrActivateCustom(profile, arguments: null, (target, _, onFailure) => launch(target, onFailure), showFailure);

    internal static bool LaunchOrActivateCustom(
        CustomApplicationProfile? profile,
        string? arguments,
        Func<string, string?, Action<string>, bool> launch,
        Action<string>? showFailure = null,
        Func<string[], string?, nint>? findRunningWindow = null,
        Func<nint, bool>? activateWindow = null,
        Func<string, nint>? findRunningPackagedWindow = null,
        Action<Func<nint>, Func<nint, bool>>? schedulePostLaunchActivation = null)
    {
        if (schedulePostLaunchActivation == null)
            CancelPendingPostLaunchActivation();

        showFailure ??= reason => ActionFeedback.ReportFailure(AppLocalization.Get("Service_Launch_OpenCustomApp"), reason);
        Func<nint, bool> activate = activateWindow ?? ActivateWindow;
        Action<Func<nint>, Func<nint, bool>> schedulePostLaunch = schedulePostLaunchActivation
            ?? ((find, act) => SchedulePostLaunchActivation(find, act));

        if (profile?.ApplicationUserModelId is { } appId)
        {
            if (!IsValidPackagedApplicationId(appId))
            {
                showFailure(AppLocalization.Get("Service_Launch_InvalidAppId"));
                return false;
            }

            Func<string, nint> findPackaged = findRunningPackagedWindow ?? FindRunningPackagedWindow;
            nint packagedWindow = findPackaged(appId);
            if (packagedWindow != 0 && activate(packagedWindow))
            {
                return true;
            }

            if (!launch($@"shell:AppsFolder\{appId}", null, showFailure))
            {
                return false;
            }

            schedulePostLaunch(() => findPackaged(appId), activate);
            return true;
        }

        if (profile == null || string.IsNullOrWhiteSpace(profile.ExecutablePath))
        {
            showFailure(AppLocalization.Get("Service_Launch_ReselectApp"));
            return false;
        }
        if (!File.Exists(profile.ExecutablePath))
        {
            AppLogger.Warn($"Custom application executable missing: {profile.ExecutablePath}", "WindowsApplicationLauncher");
            showFailure(AppLocalization.Get("Service_Launch_ExeNotFound"));
            return false;
        }

        string executable = Path.GetFullPath(profile.ExecutablePath);
        string? trimmedArgs = string.IsNullOrWhiteSpace(arguments) ? null : arguments.Trim();

        string processName = Path.GetFileNameWithoutExtension(executable);
        Func<string[], string?, nint> findWindow = findRunningWindow ?? FindRunningWindow;
        nint window = findWindow([processName], executable);
        if (window != 0)
        {
            if (!activate(window))
            {
                showFailure(AppLocalization.Get("Service_Launch_FocusAppFailed"));
                return false;
            }
        }
        else
        {
            if (!launch(executable, trimmedArgs, showFailure))
            {
                return false;
            }

            schedulePostLaunch(() => findWindow([processName], executable), activate);
        }

        return true;
    }

    public static bool OpenUrl(string? rawUrl, Action<string>? showFailure = null)
    {
        showFailure ??= reason => ActionFeedback.ReportFailure(AppLocalization.Get("Service_Launch_OpenUrl"), reason);
        if (!CustomActionUrlPolicy.TryValidateUrl(rawUrl, out var uri) || uri == null)
        {
            showFailure(AppLocalization.Get("Service_Launch_InvalidUrl"));
            return false;
        }

        return OpenShellTarget(uri.AbsoluteUri, arguments: null, $"open URL '{uri.Scheme}'", showFailure);
    }

    private static bool OpenApplicationTarget(string filePath, Action<string>? showFailure = null) =>
        OpenApplicationTarget(filePath, arguments: null, showFailure);

    private static bool OpenApplicationTarget(string filePath, string? arguments, Action<string>? showFailure = null) =>
        OpenShellTarget(filePath, arguments, $"launch '{filePath}'",
            showFailure ?? (reason => ActionFeedback.ReportFailure(AppLocalization.Get("Service_Launch_OpenApp"), reason)));

    private static bool OpenShellTarget(string target, string? arguments, string operation, Action<string> showFailure) => TryOpenShellTarget(
        target,
        arguments,
        operation,
        ExplorerShellLauncher.IsCurrentProcessElevated,
        static (file, args) => ExplorerShellLauncher.Open(file, args),
        static (file, args) => Process.Start(new ProcessStartInfo(file)
        {
            Arguments = args ?? string.Empty,
            UseShellExecute = true
        })?.Dispose(),
        showFailure);

    internal static bool TryOpenShellTarget(
        string target,
        string operation,
        Func<bool> isElevated,
        Action<string> openViaExplorer,
        Action<string> openDirectly,
        Action<string>? showFailure = null) =>
        TryOpenShellTarget(
            target,
            arguments: null,
            operation,
            isElevated,
            (file, _) => openViaExplorer(file),
            (file, _) => openDirectly(file),
            showFailure);

    internal static bool TryOpenShellTarget(
        string target,
        string? arguments,
        string operation,
        Func<bool> isElevated,
        Action<string, string?> openViaExplorer,
        Action<string, string?> openDirectly,
        Action<string>? showFailure = null)
    {
        try
        {
            if (isElevated())
                openViaExplorer(target, arguments);
            else
                openDirectly(target, arguments);

            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to {operation}: {ex.Message}", nameof(WindowsApplicationLauncher));
            showFailure?.Invoke(ex.Message);
            return false;
        }
    }

    internal static bool TryOpenBackgroundTarget(string target, out Exception? error) =>
        TryOpenBackgroundTarget(
            target,
            ExplorerShellLauncher.IsCurrentProcessElevated,
            static (file, showCmd) => ExplorerShellLauncher.Open(file, null, showCmd),
            static (file, showCmd) =>
            {
                nint result = ShellExecuteW(0, null, file, null, null, showCmd);
                if (result <= 32)
                {
                    throw new Win32Exception((int)result, $"ShellExecuteW failed with code {(int)result}.");
                }
            },
            out error);

    internal static bool TryOpenBackgroundTarget(
        string target,
        Func<bool> isElevated,
        Action<string, int> openViaExplorer,
        Action<string, int> openDirectly,
        out Exception? error)
    {
        try
        {
            if (isElevated())
                openViaExplorer(target, ExplorerShellLauncher.ShowNoActivate);
            else
                openDirectly(target, ExplorerShellLauncher.ShowNoActivate);

            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex;
            AppLogger.Warn($"Failed to launch '{target}' in background: {ex.Message}", nameof(WindowsApplicationLauncher));
            return false;
        }
    }

    internal static string? ResolveStandaloneTarget(
        AppLaunchTarget target,
        Func<string, bool>? fileExists = null,
        Func<string, string?>? resolveAppPathRegistry = null,
        Func<IEnumerable<string>>? enumerateStartMenuShortcuts = null)
    {
        Func<string, bool> exists = fileExists ?? File.Exists;
        Func<string, string?> resolveAppPath = resolveAppPathRegistry
            ?? (exeName => TryResolveAppPathRegistry(exeName, out string? path) ? path : null);
        Func<IEnumerable<string>> enumerateShortcuts = enumerateStartMenuShortcuts ?? EnumerateStartMenuShortcuts;

        foreach (string rawPath in target.CandidatePaths)
        {
            string expanded = Environment.ExpandEnvironmentVariables(rawPath);
            if (exists(expanded))
            {
                return expanded;
            }
        }

        foreach (string exeName in target.ExecutableNames)
        {
            string? path = resolveAppPath(exeName);
            if (!string.IsNullOrWhiteSpace(path))
            {
                return path;
            }
        }

        string[] keywords = target.StartMenuKeywords is { Count: > 0 }
            ? [.. target.StartMenuKeywords]
            : [.. target.ProcessNames];

        return ResolveStartMenuShortcut(enumerateShortcuts(), keywords);
    }

    private static string? ResolveLaunchTarget(
        PresetApplication app,
        AppLaunchTarget target,
        bool includeAppNameKeyword,
        Func<string, bool>? fileExists = null,
        Func<string, string?>? resolveAppPathRegistry = null,
        Func<IEnumerable<string>>? enumerateStartMenuShortcuts = null)
    {
        Func<string, bool> exists = fileExists ?? File.Exists;
        Func<string, string?> resolveAppPath = resolveAppPathRegistry
            ?? (exeName => TryResolveAppPathRegistry(exeName, out string? path) ? path : null);
        Func<IEnumerable<string>> enumerateShortcuts = enumerateStartMenuShortcuts ?? EnumerateStartMenuShortcuts;

        foreach (string rawPath in target.CandidatePaths)
        {
            string expanded = Environment.ExpandEnvironmentVariables(rawPath);
            if (exists(expanded))
            {
                return expanded;
            }
        }

        foreach (string exeName in target.ExecutableNames)
        {
            string? path = resolveAppPath(exeName);
            if (!string.IsNullOrWhiteSpace(path))
            {
                return path;
            }
        }

        string[] keywords = target.StartMenuKeywords is { Count: > 0 }
            ? [.. target.StartMenuKeywords]
            : includeAppNameKeyword
                ? [app.ToString(), .. target.ProcessNames]
                : [.. target.ProcessNames];

        return ResolveStartMenuShortcut(enumerateShortcuts(), keywords);
    }

    private static IEnumerable<string> EnumerateStartMenuShortcuts()
    {
        if (!OperatingSystem.IsWindows()) yield break;

        string[] roots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
        ];

        foreach (string root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories).ToArray();
            }
            catch
            {
                continue;
            }

            foreach (string lnk in files)
            {
                yield return lnk;
            }
        }
    }

    internal static string? ResolveStartMenuShortcut(IEnumerable<string> shortcuts, IReadOnlyList<string> keywords)
    {
        string[] list = shortcuts as string[] ?? shortcuts.ToArray();
        if (list.Length == 0 || keywords.Count == 0)
            return null;

        foreach (string keyword in keywords)
        {
            foreach (string lnk in list)
            {
                string fileName = Path.GetFileNameWithoutExtension(lnk);
                if (fileName.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                {
                    return lnk;
                }
            }
        }

        return null;
    }

    private static bool TryResolveAppPathRegistry(string exeName, out string? resolvedPath)
    {
        resolvedPath = null;
        if (!OperatingSystem.IsWindows()) return false;

        string subKey = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exeName}";
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
                using var key = baseKey.OpenSubKey(subKey);
                if (key?.GetValue(null) is string value && !string.IsNullOrWhiteSpace(value))
                {
                    string cleaned = value.Trim().Trim('"');
                    if (File.Exists(cleaned))
                    {
                        resolvedPath = cleaned;
                        return true;
                    }
                }
            }
            catch { }
        }

        return false;
    }

    internal static bool IsAnyProcessRunning(IReadOnlyList<string> processNames)
    {
        foreach (string name in processNames)
        {
            Process[]? processes = null;
            try
            {
                processes = Process.GetProcessesByName(name);
                if (processes.Length > 0) return true;
            }
            catch { }
            finally
            {
                if (processes != null)
                {
                    foreach (var process in processes) process.Dispose();
                }
            }
        }
        return false;
    }

    private static bool IsAnyProcessRunning(string[] processNames) =>
        IsAnyProcessRunning((IReadOnlyList<string>)processNames);


    private static nint FindRunningWindow(string[] processNames, string? executable = null)
    {
        nint fallbackWindow = 0;
        foreach (string name in processNames)
        {
            Process[] processes;
            try { processes = Process.GetProcessesByName(name); }
            catch { continue; }
            try
            {
                foreach (var process in processes)
                {
                    nint window = GetProcessWindowHandle(process);
                    if (window == 0) continue;
                    if (executable == null)
                        return window;

                    string? procExe = ForegroundApplication.ReadExecutablePath((uint)process.Id);
                    if (string.Equals(executable, procExe, StringComparison.OrdinalIgnoreCase))
                        return window;

                    if (fallbackWindow == 0 && IsSameOrChildDirectory(executable, procExe))
                        fallbackWindow = window;
                }
            }
            catch { }
            finally
            {
                foreach (var process in processes) process.Dispose();
            }
        }

        if (fallbackWindow != 0 || executable == null || !OperatingSystem.IsWindows() || !IsDedicatedAppDirectory(executable))
            return fallbackWindow;

        // Second pass for launcher-stub executables (e.g., DingtalkLauncher.exe -> DingTalk.exe)
        // whose running child window belongs to a different process name under the same install folder.
        foreach (var (window, windowPid) in EnumerateTopLevelWindows())
        {
            string? procExe = ForegroundApplication.ReadExecutablePath(windowPid);
            if (IsSameOrChildDirectory(executable, procExe))
                return window;
        }

        return 0;
    }

    private static nint FindRunningPackagedWindow(string appId)
    {
        if (!OperatingSystem.IsWindows())
            return 0;

        int bangIndex = appId.IndexOf('!');
        if (bangIndex <= 0)
            return 0;

        string packageFamilyName = appId[..bangIndex];
        nint pfnFallbackWindow = 0;
        foreach (var (window, windowPid) in EnumerateTopLevelWindows())
        {
            try
            {
                uint effectivePid = ResolveEffectiveProcessId(window, windowPid);
                string? procAppId = ForegroundApplication.TryReadApplicationUserModelId(effectivePid);
                if (string.Equals(procAppId, appId, StringComparison.OrdinalIgnoreCase))
                    return window;

                if (pfnFallbackWindow == 0)
                {
                    string? procPfn = ForegroundApplication.TryReadPackageFamilyName(effectivePid);
                    if (string.Equals(procPfn, packageFamilyName, StringComparison.OrdinalIgnoreCase))
                        pfnFallbackWindow = window;
                }
            }
            catch
            {
                // Ignore inaccessible or exiting processes.
            }
        }

        return pfnFallbackWindow;
    }

    private static uint ResolveEffectiveProcessId(nint topLevelWindow, uint windowPid)
    {
        string? exePath = ForegroundApplication.ReadExecutablePath(windowPid);
        if (exePath == null || !exePath.EndsWith("\\ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            return windowPid;

        uint fallbackChildPid = 0;
        uint packagedChildPid = 0;
        EnumChildWindows(topLevelWindow, (childHwnd, _) =>
        {
            if (GetWindowThreadProcessId(childHwnd, out uint childPid) != 0 && childPid != 0 && childPid != windowPid)
            {
                if (fallbackChildPid == 0)
                    fallbackChildPid = childPid;

                if (ForegroundApplication.TryReadApplicationUserModelId(childPid) != null ||
                    ForegroundApplication.TryReadPackageFamilyName(childPid) != null)
                {
                    packagedChildPid = childPid;
                    return false;
                }
            }
            return true;
        }, 0);
        return packagedChildPid != 0 ? packagedChildPid : (fallbackChildPid != 0 ? fallbackChildPid : windowPid);
    }

    private static string TryReadProcessName(uint processId, string? exePath)
    {
        if (!string.IsNullOrWhiteSpace(exePath))
            return Path.GetFileNameWithoutExtension(exePath);

        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName;
        }
        catch
        {
            return string.Empty;
        }
    }

    internal static bool IsSameOrChildDirectory(string executablePath, string? candidatePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || string.IsNullOrWhiteSpace(candidatePath))
            return false;

        string? baseDir = Path.GetDirectoryName(executablePath);
        string? candidateDir = Path.GetDirectoryName(candidatePath);
        if (string.IsNullOrWhiteSpace(baseDir) || string.IsNullOrWhiteSpace(candidateDir))
            return false;

        string normalizedBase = baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string normalizedCandidate = candidateDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(normalizedCandidate, normalizedBase, StringComparison.OrdinalIgnoreCase))
            return true;

        return normalizedCandidate.StartsWith(normalizedBase + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || normalizedCandidate.StartsWith(normalizedBase + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsDedicatedAppDirectory(string executablePath)
    {
        string? baseDir = Path.GetDirectoryName(executablePath);
        if (string.IsNullOrWhiteSpace(baseDir))
            return false;

        string normalized = baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (normalized.Length <= 2 || normalized.EndsWith(':'))
            return false;

        normalized = normalized.Replace('/', '\\');

        string[] sharedSuffixes =
        [
            @"\Windows",
            @"\Windows\System32",
            @"\Windows\SysWOW64",
            @"\Program Files",
            @"\Program Files (x86)",
            @"\ProgramData",
            @"\Desktop",
            @"\Downloads",
            @"\AppData\Local",
            @"\AppData\Roaming",
            @"\AppData\Local\Programs",
            @"\AppData\Local\Microsoft\WindowsApps"
        ];

        foreach (string suffix in sharedSuffixes)
        {
            if (normalized.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    private static nint GetProcessWindowHandle(Process process)
    {
        try
        {
            nint mainWindow = process.MainWindowHandle;
            if (mainWindow != 0 && (!OperatingSystem.IsWindows() || (IsWindow(mainWindow) && IsEligibleTopLevelWindow(mainWindow))))
                return mainWindow;
        }
        catch
        {
            return 0;
        }

        if (!OperatingSystem.IsWindows())
            return 0;

        return FindTopLevelWindowForProcess((uint)process.Id);
    }

    private static List<(nint Window, uint ProcessId)> EnumerateTopLevelWindows()
    {
        var results = new List<(nint Window, uint ProcessId)>();
        uint selfPid = (uint)Environment.ProcessId;
        EnumWindows((hWnd, _) =>
        {
            if (!IsEligibleTopLevelWindow(hWnd))
                return true;

            if (GetWindowThreadProcessId(hWnd, out uint windowPid) == 0 || windowPid == 0 || windowPid == selfPid)
                return true;

            results.Add((hWnd, windowPid));
            return true;
        }, 0);
        return results;
    }

    private static nint FindTopLevelWindowForProcess(uint processId)
    {
        nint found = 0;
        EnumWindows((hWnd, _) =>
        {
            if (GetWindowThreadProcessId(hWnd, out uint windowPid) == 0 || windowPid != processId)
                return true;

            if (!IsEligibleTopLevelWindow(hWnd))
                return true;

            found = hWnd;
            return false;
        }, 0);
        return found;
    }

    private static bool IsEligibleTopLevelWindow(nint hWnd)
    {
        if (GetWindow(hWnd, GwOwner) != 0)
            return false;

        if (!IsWindowVisible(hWnd) && !IsIconic(hWnd))
            return false;

        if ((GetWindowLong(hWnd, GwlExStyle) & WsExToolWindow) != 0)
            return false;

        if (IsShellChromeWindowClass(TryReadWindowClassName(hWnd)))
            return false;

        return true;
    }

    internal static bool IsShellChromeWindowClass(string? className) =>
        className is not null &&
        (className.Equals("Progman", StringComparison.OrdinalIgnoreCase) ||
         className.Equals("WorkerW", StringComparison.OrdinalIgnoreCase) ||
         className.Equals("Shell_TrayWnd", StringComparison.OrdinalIgnoreCase) ||
         className.Equals("Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase) ||
         className.Equals("NotifyIconOverflowWindow", StringComparison.OrdinalIgnoreCase) ||
         className.Equals("Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase));

    private static string? TryReadWindowClassName(nint hWnd)
    {
        var sb = new StringBuilder(256);
        int len = GetClassName(hWnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len) : null;
    }

    private static void CancelPendingPostLaunchActivation()
    {
        lock (PostLaunchLock)
        {
            if (_postLaunchActivationCts is { } previous)
            {
                _postLaunchActivationCts = null;
                try { previous.Cancel(); }
                catch { }
            }
        }
    }

    internal static void SchedulePostLaunchActivation(
        Func<nint> findWindow,
        Func<nint, bool> activateWindow,
        int maxAttempts = PostLaunchActivationAttempts,
        int intervalMs = PostLaunchActivationIntervalMs)
    {
        var cts = new CancellationTokenSource();
        CancellationToken token = cts.Token;
        lock (PostLaunchLock)
        {
            if (_postLaunchActivationCts is { } previous)
            {
                try { previous.Cancel(); }
                catch { }
            }
            _postLaunchActivationCts = cts;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                for (int attempt = 0; attempt < maxAttempts; attempt++)
                {
                    await Task.Delay(intervalMs, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested)
                        return;

                    try
                    {
                        nint hwnd = findWindow();
                        if (hwnd != 0 && activateWindow(hwnd))
                            return;
                    }
                    catch
                    {
                        // Best-effort post-launch activation; never crash background thread.
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer launch/activation request.
            }
            finally
            {
                lock (PostLaunchLock)
                {
                    if (ReferenceEquals(_postLaunchActivationCts, cts))
                        _postLaunchActivationCts = null;
                }
                cts.Dispose();
            }
        }, CancellationToken.None);
    }

    private static bool ActivateWindow(nint window)
    {
        if (!OperatingSystem.IsWindows() || window == 0 || !IsWindow(window))
            return false;

        nint target = ResolveActivationTarget(window);
        if (!IsIconic(window) && !IsIconic(target) && IsWindowVisible(target) && IsWindowOrOwnerForeground(target, window))
            return true;

        if (IsIconic(window))
            ShowWindow(window, SwRestore);
        if (target != window && IsIconic(target))
            ShowWindow(target, SwRestore);
        else if (!IsWindowVisible(target))
            ShowWindow(target, SwShow);

        if (SetForegroundWindow(target) && IsWindowOrOwnerForeground(target, window))
            return true;

        nint foregroundWindow = GetForegroundWindow();
        uint foregroundThreadId = foregroundWindow != 0
            ? GetWindowThreadProcessId(foregroundWindow, out _)
            : 0;
        uint currentThreadId = GetCurrentThreadId();
        uint targetThreadId = GetWindowThreadProcessId(target, out _);

        bool attachedForeground = false;
        bool attachedTarget = false;

        try
        {
            if (foregroundThreadId != 0 && foregroundThreadId != currentThreadId)
                attachedForeground = AttachThreadInput(currentThreadId, foregroundThreadId, true);

            if (targetThreadId != 0 && targetThreadId != currentThreadId && targetThreadId != foregroundThreadId)
                attachedTarget = AttachThreadInput(currentThreadId, targetThreadId, true);

            AllowSetForegroundWindow(AsfwAny);
            if (IsIconic(window))
                ShowWindow(window, SwRestore);
            if (target != window && IsIconic(target))
                ShowWindow(target, SwRestore);
            BringWindowToTop(target);
            SetForegroundWindow(target);
        }
        finally
        {
            if (attachedTarget)
                AttachThreadInput(currentThreadId, targetThreadId, false);
            if (attachedForeground)
                AttachThreadInput(currentThreadId, foregroundThreadId, false);
        }

        if (IsWindowOrOwnerForeground(target, window))
            return true;

        SwitchToThisWindow(target, true);
        if (IsWindowOrOwnerForeground(target, window) || SetForegroundWindow(target))
            return true;

        AppLogger.Warn($"Failed to activate window 0x{window:X} (target=0x{target:X})", nameof(WindowsApplicationLauncher));
        return false;
    }

    private static nint ResolveActivationTarget(nint window)
    {
        nint popup = GetLastActivePopup(window);
        if (popup != 0 && popup != window && IsWindow(popup) && IsWindowVisible(popup))
            return popup;
        return window;
    }

    private static bool IsWindowOrOwnerForeground(nint target, nint owner)
    {
        nint foreground = GetForegroundWindow();
        if (foreground == 0)
            return false;

        if (foreground == target || foreground == owner)
            return true;

        if (GetWindowThreadProcessId(foreground, out uint fgPid) != 0 && fgPid != 0)
        {
            if (GetWindowThreadProcessId(target, out uint targetPid) != 0 && fgPid == targetPid)
                return true;
            if (owner != target && GetWindowThreadProcessId(owner, out uint ownerPid) != 0 && fgPid == ownerPid)
                return true;
        }

        return false;
    }

    private delegate bool EnumWindowsProc(nint hWnd, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(nint hWnd);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern nint GetLastActivePopup(nint hWnd);

    [DllImport("user32.dll")]
    private static extern nint GetWindow(nint hWnd, uint uCmd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool fAttach);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint dwProcessId);

    [DllImport("user32.dll")]
    private static extern void SwitchToThisWindow(nint hWnd, [MarshalAs(UnmanagedType.Bool)] bool fAltTab);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(nint hWndParent, EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint ShellExecuteW(
        nint hwnd,
        string? operation,
        string file,
        string? parameters,
        string? directory,
        int showCmd);
}
