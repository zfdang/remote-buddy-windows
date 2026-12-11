// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using RemoteBuddy.Core.Diagnostics;

namespace RemoteBuddy.App.Services;

internal enum SingleInstanceAcquisitionOutcome
{
    Acquired,
    AlreadyRunning
}

internal readonly record struct SingleInstanceAcquisitionResult(
    SingleInstanceAcquisitionOutcome Outcome,
    Mutex? Mutex,
    bool ReplacedExisting = false);

/// <summary>
/// Creates and opens single-instance synchronization primitives with an explicit current-user ACL
/// so a non-elevated second launch can cleanly detect an already-running elevated instance,
/// while an elevated launch can cleanly replace an already-running instance in the same Windows session.
/// </summary>
internal static class SingleInstanceIpc
{
    private const string DefaultProcessName = "RemoteBuddy.App";
    private static readonly TimeSpan ElevationRelaunchWaitTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan GracefulExitWaitTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PostKillMutexWaitTimeout = TimeSpan.FromSeconds(5);
    private const int ProcessExitWaitMs = 3000;

    internal delegate bool TryAcquireMutexDelegate(string name, TimeSpan timeout, out Mutex? mutex);

    public static SingleInstanceAcquisitionResult AcquireSingleInstance(
        string mutexName,
        string exitRequestEventName,
        bool isAdministrator,
        bool isElevationRelaunch) =>
        AcquireSingleInstance(
            mutexName,
            exitRequestEventName,
            isAdministrator,
            isElevationRelaunch,
            tryAcquireMutex: TryAcquireInstanceMutex,
            trySignalExit: TrySignalExitRequestEvent,
            terminateExistingProcesses: TerminateOtherInstancesInCurrentSession,
            elevationRelaunchTimeout: ElevationRelaunchWaitTimeout,
            gracefulExitTimeout: GracefulExitWaitTimeout,
            postKillTimeout: PostKillMutexWaitTimeout);

    internal static SingleInstanceAcquisitionResult AcquireSingleInstance(
        string mutexName,
        string exitRequestEventName,
        bool isAdministrator,
        bool isElevationRelaunch,
        TryAcquireMutexDelegate tryAcquireMutex,
        Func<string, bool> trySignalExit,
        Func<bool> terminateExistingProcesses,
        TimeSpan elevationRelaunchTimeout,
        TimeSpan gracefulExitTimeout,
        TimeSpan postKillTimeout)
    {
        TimeSpan initialTimeout = isElevationRelaunch ? elevationRelaunchTimeout : TimeSpan.Zero;
        if (tryAcquireMutex(mutexName, initialTimeout, out var mutex))
        {
            return new SingleInstanceAcquisitionResult(SingleInstanceAcquisitionOutcome.Acquired, mutex, ReplacedExisting: false);
        }

        if (!isAdministrator)
        {
            return new SingleInstanceAcquisitionResult(SingleInstanceAcquisitionOutcome.AlreadyRunning, null);
        }

        AppLogger.Info("Another Remote Buddy instance is running; elevated launch will replace it.", nameof(SingleInstanceIpc));

        // Prefer graceful exit first so a compatible build cleanly stops its ETW trace session and releases Bluetooth.
        if (trySignalExit(exitRequestEventName))
        {
            AppLogger.Info("Signaled existing Remote Buddy instance to exit gracefully; waiting for mutex release.", nameof(SingleInstanceIpc));
            if (tryAcquireMutex(mutexName, gracefulExitTimeout, out mutex))
            {
                return new SingleInstanceAcquisitionResult(SingleInstanceAcquisitionOutcome.Acquired, mutex, ReplacedExisting: true);
            }
            AppLogger.Warn("Existing Remote Buddy instance did not release mutex after graceful exit signal; attempting forced termination.", nameof(SingleInstanceIpc));
        }

        bool terminatedAll = terminateExistingProcesses();
        if (tryAcquireMutex(mutexName, postKillTimeout, out mutex))
        {
            return new SingleInstanceAcquisitionResult(SingleInstanceAcquisitionOutcome.Acquired, mutex, ReplacedExisting: true);
        }

        AppLogger.Warn(
            $"Failed to take over single-instance mutex '{mutexName}' after elevated termination attempt (terminatedAll={terminatedAll}).",
            nameof(SingleInstanceIpc));
        return new SingleInstanceAcquisitionResult(SingleInstanceAcquisitionOutcome.AlreadyRunning, null);
    }

    public static bool TryAcquireInstanceMutex(string name, TimeSpan timeout, out Mutex? mutex)
    {
        mutex = null;
        try
        {
            // Open an existing mutex with minimal required rights first so non-elevated instances
            // do not request MUTEX_ALL_ACCESS (which MutexAcl.Create demands internally on open).
            if (MutexAcl.TryOpenExisting(name, MutexRights.Synchronize | MutexRights.Modify, out var existing) && existing != null)
            {
                return TryWaitForMutex(existing, timeout, out mutex);
            }

            var candidate = CreateMutexWithCurrentUserAccess(name);
            return TryWaitForMutex(candidate, timeout, out mutex);
        }
        catch (UnauthorizedAccessException ex)
        {
            // Another instance (typically an elevated process with a restrictive default DACL)
            // already owns the mutex in this session.
            AppLogger.Debug($"Instance mutex '{name}' is already owned with higher privileges: {ex.Message}", nameof(SingleInstanceIpc));
            return false;
        }
    }

    private static bool TryWaitForMutex(Mutex candidate, TimeSpan timeout, out Mutex? acquired)
    {
        acquired = null;
        try
        {
            if (!candidate.WaitOne(timeout))
            {
                candidate.Dispose();
                return false;
            }
        }
        catch (AbandonedMutexException)
        {
            // The previous instance stopped without releasing ownership.
        }

        acquired = candidate;
        return true;
    }

    public static EventWaitHandle CreateShowWindowEvent(string name)
    {
        try
        {
            var security = BuildEventSecurityForCurrentUser();
            if (security != null)
            {
                return EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, name, out _, security);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"Falling back to default ACL for activation event '{name}': {ex.Message}", nameof(SingleInstanceIpc));
        }

        return new EventWaitHandle(false, EventResetMode.AutoReset, name);
    }

    public static EventWaitHandle CreateExitRequestEvent(string name)
    {
        try
        {
            var security = BuildAdminOnlyEventSecurity();
            return EventWaitHandleAcl.Create(false, EventResetMode.AutoReset, name, out _, security);
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"Falling back to default ACL for exit request event '{name}': {ex.Message}", nameof(SingleInstanceIpc));
        }

        return new EventWaitHandle(false, EventResetMode.AutoReset, name);
    }

    public static bool TrySignalShowWindowEvent(string name) => TrySignalEvent(name);

    public static bool TrySignalExitRequestEvent(string name) => TrySignalEvent(name);

    private static bool TrySignalEvent(string name)
    {
        try
        {
            if (EventWaitHandleAcl.TryOpenExisting(name, EventWaitHandleRights.Modify, out var waitEvent) && waitEvent != null)
            {
                using (waitEvent)
                {
                    waitEvent.Set();
                    return true;
                }
            }
        }
        catch
        {
            // Fall through to standard open attempt.
        }

        try
        {
            if (EventWaitHandle.TryOpenExisting(name, out var waitEvent))
            {
                using (waitEvent)
                {
                    waitEvent.Set();
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"Could not signal event '{name}': {ex.Message}", nameof(SingleInstanceIpc));
        }

        return false;
    }

    internal static bool IsRemoteBuddyExecutableIdentity(string? executablePath, FileVersionInfo? versionInfo) =>
        IsRemoteBuddyExecutableIdentity(
            executablePath,
            versionInfo?.ProductName,
            versionInfo?.InternalName,
            versionInfo?.OriginalFilename);

    internal static bool IsRemoteBuddyExecutableIdentity(
        string? executablePath,
        string? productName,
        string? internalName,
        string? originalFilename)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return false;

        string fileName = Path.GetFileName(executablePath);
        if (!string.Equals(fileName, DefaultProcessName + ".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return MatchesRemoteBuddyIdentityToken(originalFilename) ||
               MatchesRemoteBuddyIdentityToken(internalName) ||
               MatchesRemoteBuddyIdentityToken(productName);
    }

    private static bool MatchesRemoteBuddyIdentityToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        string trimmed = value.Trim();
        return string.Equals(trimmed, DefaultProcessName, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, DefaultProcessName + ".dll", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, DefaultProcessName + ".exe", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("Remote Buddy", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("RemoteBuddy", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool TerminateOtherInstancesInCurrentSession()
    {
        int currentPid = Environment.ProcessId;
        int currentSessionId;
        using (var current = Process.GetCurrentProcess())
        {
            currentSessionId = current.SessionId;
        }

        var targets = new Dictionary<int, Process>();
        try
        {
            Process[] matches;
            try
            {
                matches = Process.GetProcessesByName(DefaultProcessName);
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Failed to enumerate processes named '{DefaultProcessName}': {ex.Message}", nameof(SingleInstanceIpc));
                return false;
            }

            foreach (var proc in matches)
            {
                int pid = -1;
                bool keep = false;
                try
                {
                    pid = proc.Id;
                    if (pid != currentPid && !targets.ContainsKey(pid) && proc.SessionId == currentSessionId)
                    {
                        targets[pid] = proc;
                        keep = true;
                    }
                }
                catch
                {
                    // Process may have exited or denied session query.
                }
                finally
                {
                    if (!keep)
                    {
                        proc.Dispose();
                    }
                }
            }

            if (targets.Count == 0)
            {
                AppLogger.Warn("No other Remote Buddy processes found in the current Windows session to terminate.", nameof(SingleInstanceIpc));
                return false;
            }

            bool allTerminated = true;
            foreach (var (pid, proc) in targets)
            {
                if (pid == currentPid) continue;

                string? exePath;
                FileVersionInfo? versionInfo;
                try
                {
                    exePath = proc.MainModule?.FileName;
                    versionInfo = !string.IsNullOrWhiteSpace(exePath) ? FileVersionInfo.GetVersionInfo(exePath) : null;
                }
                catch (InvalidOperationException)
                {
                    // Process already exited.
                    continue;
                }
                catch (Win32Exception ex)
                {
                    allTerminated = false;
                    AppLogger.Warn($"Cannot inspect executable identity for PID={pid}; skipping termination: {ex.Message} (Win32Error={ex.NativeErrorCode})", nameof(SingleInstanceIpc));
                    continue;
                }
                catch (Exception ex)
                {
                    allTerminated = false;
                    AppLogger.Warn($"Cannot inspect executable identity for PID={pid}; skipping termination: {ex.Message}", nameof(SingleInstanceIpc));
                    continue;
                }

                if (!IsRemoteBuddyExecutableIdentity(exePath, versionInfo))
                {
                    allTerminated = false;
                    AppLogger.Warn(
                        $"Skipping termination of PID={pid} because executable identity did not match Remote Buddy (exe={exePath ?? "unknown"}, product={versionInfo?.ProductName ?? "unknown"}).",
                        nameof(SingleInstanceIpc));
                    continue;
                }

                try
                {
                    AppLogger.Info($"Terminating existing Remote Buddy process PID={pid} (exe={exePath})", nameof(SingleInstanceIpc));
                    // Use Kill() without entireProcessTree so an elevated relaunch child can never kill itself
                    // through an ancestor process tree; worker processes share the RemoteBuddy.App name and are
                    // enumerated individually above.
                    proc.Kill();
                    if (!proc.WaitForExit(ProcessExitWaitMs))
                    {
                        allTerminated = false;
                        AppLogger.Warn($"Timed out waiting for Remote Buddy process PID={pid} to exit after Kill.", nameof(SingleInstanceIpc));
                    }
                }
                catch (InvalidOperationException)
                {
                    // Process already exited.
                }
                catch (ArgumentException)
                {
                    // Process already exited.
                }
                catch (Win32Exception ex)
                {
                    allTerminated = false;
                    AppLogger.Warn($"Failed to terminate Remote Buddy process PID={pid}: {ex.Message} (Win32Error={ex.NativeErrorCode})", nameof(SingleInstanceIpc));
                }
                catch (Exception ex)
                {
                    allTerminated = false;
                    AppLogger.Warn($"Unexpected error terminating Remote Buddy process PID={pid}: {ex.Message}", nameof(SingleInstanceIpc));
                }
            }

            return allTerminated;
        }
        finally
        {
            foreach (var proc in targets.Values)
            {
                proc.Dispose();
            }
        }
    }

    private static Mutex CreateMutexWithCurrentUserAccess(string name)
    {
        try
        {
            var security = BuildMutexSecurityForCurrentUser();
            if (security != null)
            {
                return MutexAcl.Create(initiallyOwned: false, name, out _, security);
            }
        }
        catch (UnauthorizedAccessException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"Falling back to default ACL for instance mutex '{name}': {ex.Message}", nameof(SingleInstanceIpc));
        }

        return new Mutex(false, name);
    }

    internal static MutexSecurity? BuildMutexSecurityForCurrentUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is not { } userSid) return null;

        var security = new MutexSecurity();
        security.AddAccessRule(new MutexAccessRule(
            userSid,
            MutexRights.Synchronize | MutexRights.Modify,
            AccessControlType.Allow));
        security.AddAccessRule(new MutexAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            MutexRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new MutexAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            MutexRights.FullControl,
            AccessControlType.Allow));
        return security;
    }

    internal static EventWaitHandleSecurity? BuildEventSecurityForCurrentUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is not { } userSid) return null;

        var security = new EventWaitHandleSecurity();
        security.AddAccessRule(new EventWaitHandleAccessRule(
            userSid,
            EventWaitHandleRights.Synchronize | EventWaitHandleRights.Modify,
            AccessControlType.Allow));
        security.AddAccessRule(new EventWaitHandleAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            EventWaitHandleRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new EventWaitHandleAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            EventWaitHandleRights.FullControl,
            AccessControlType.Allow));
        return security;
    }

    internal static EventWaitHandleSecurity BuildAdminOnlyEventSecurity()
    {
        var security = new EventWaitHandleSecurity();
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is { } userSid)
        {
            // Allow the creating user to wait on the event it owns, while restricting Modify (Set)
            // to Administrators and LocalSystem so a standard launch cannot terminate an elevated instance.
            security.AddAccessRule(new EventWaitHandleAccessRule(
                userSid,
                EventWaitHandleRights.Synchronize,
                AccessControlType.Allow));
        }
        security.AddAccessRule(new EventWaitHandleAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            EventWaitHandleRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new EventWaitHandleAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            EventWaitHandleRights.FullControl,
            AccessControlType.Allow));
        return security;
    }
}
