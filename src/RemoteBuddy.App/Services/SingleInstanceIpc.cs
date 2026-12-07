// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Security.AccessControl;
using System.Security.Principal;
using RemoteBuddy.Core.Diagnostics;

namespace RemoteBuddy.App.Services;

/// <summary>
/// Creates and opens single-instance synchronization primitives with an explicit current-user ACL
/// so a non-elevated second launch can cleanly detect and wake up an already-running elevated instance.
/// </summary>
internal static class SingleInstanceIpc
{
    public static bool TryAcquireInstanceMutex(string name, TimeSpan timeout, out Mutex? mutex)
    {
        mutex = null;
        try
        {
            var candidate = CreateMutexWithCurrentUserAccess(name);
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

            mutex = candidate;
            return true;
        }
        catch (UnauthorizedAccessException ex)
        {
            // Another instance (typically an elevated process with a restrictive default DACL)
            // already owns the mutex in this session.
            AppLogger.Debug($"Instance mutex '{name}' is already owned with higher privileges: {ex.Message}", nameof(SingleInstanceIpc));
            return false;
        }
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

    public static bool TrySignalShowWindowEvent(string name)
    {
        try
        {
            if (EventWaitHandleAcl.TryOpenExisting(name, EventWaitHandleRights.Modify, out var showEvent) && showEvent != null)
            {
                using (showEvent)
                {
                    showEvent.Set();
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
            if (EventWaitHandle.TryOpenExisting(name, out var showEvent))
            {
                using (showEvent)
                {
                    showEvent.Set();
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"Could not signal activation event '{name}': {ex.Message}", nameof(SingleInstanceIpc));
        }

        return false;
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
}
