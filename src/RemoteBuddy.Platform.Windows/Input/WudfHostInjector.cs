// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Platform.Windows.Bluetooth;

namespace RemoteBuddy.Platform.Windows.Input;

public enum WudfInjectResultKind
{
    Injected,
    AlreadyLoaded,
    Skipped,
    Failed
}

public readonly record struct WudfInjectResult(
    WudfInjectResultKind Kind,
    string Reason,
    int Win32Error = 0,
    string? ActualHash = null,
    string? LoadedModulePath = null)
{
    internal static WudfInjectResult ArchitectureCheckFailure(int win32Error) =>
        win32Error == 0
            ? new(WudfInjectResultKind.Skipped, "target_arch_mismatch")
            : new(WudfInjectResultKind.Failed, "target_arch_check_failed", win32Error);

    public bool Succeeded => Kind is WudfInjectResultKind.Injected or WudfInjectResultKind.AlreadyLoaded;
}

/// <summary>
/// Stages the verified Frida Gadget DLL/config/script into a per-host directory under the
/// application's own directory and injects it into the validated target WUDFHost.exe process
/// (x64 elevated only).
/// </summary>
public static class WudfHostInjector
{
    private const uint PROCESS_CREATE_THREAD = 0x0002;
    private const uint PROCESS_QUERY_INFORMATION = 0x0400;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint PROCESS_VM_OPERATION = 0x0008;
    private const uint PROCESS_VM_WRITE = 0x0020;
    private const uint PROCESS_VM_READ = 0x0010;
    private const uint MEM_COMMIT = 0x1000;
    private const uint MEM_RESERVE = 0x2000;
    private const uint MEM_RELEASE = 0x8000;
    private const uint PAGE_READWRITE = 0x04;
    private const uint WAIT_OBJECT_0 = 0;
    private const uint WAIT_TIMEOUT = 258;
    private const uint STILL_ACTIVE = 259;
    private const uint WAIT_FAILED = 0xFFFFFFFF;
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;
    private const int ERROR_NOT_ALL_ASSIGNED = 1300;
    private const int ERROR_INVALID_PARAMETER = 87;
    private const int ERROR_NO_MORE_FILES = 18;
    private const uint TH32CS_SNAPMODULE = 0x00000008;
    private const uint TH32CS_SNAPMODULE32 = 0x00000010;

    private static SecurityIdentifier? _localServiceSid;

    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier GetLocalServiceSid() =>
        _localServiceSid ??= new SecurityIdentifier(WellKnownSidType.LocalServiceSid, null);

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID_AND_ATTRIBUTES { public LUID Luid; public uint Attributes; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES { public uint PrivilegeCount; public LUID_AND_ATTRIBUTES Privileges; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MODULEENTRY32W
    {
        public uint dwSize;
        public uint th32ModuleID;
        public uint th32ProcessID;
        public uint GlblcntUsage;
        public uint ProccntUsage;
        public IntPtr modBaseAddr;
        public uint modBaseSize;
        public IntPtr hModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExePath;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, nuint dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, nuint nSize, out nuint lpNumberOfBytesWritten);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, nuint dwSize, uint dwFreeType);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandleW(string lpModuleName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateRemoteThread(IntPtr hProcess, IntPtr lpThreadAttributes, nuint dwStackSize,
        IntPtr lpStartAddress, IntPtr lpParameter, uint dwCreationFlags, out uint lpThreadId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeThread(IntPtr hThread, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Module32FirstW(IntPtr hSnapshot, ref MODULEENTRY32W lpme);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Module32NextW(IntPtr hSnapshot, ref MODULEENTRY32W lpme);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsWow64Process2(IntPtr hProcess, out ushort processMachine, out ushort nativeMachine);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr TokenHandle, bool DisableAllPrivileges,
        ref TOKEN_PRIVILEGES NewState, uint BufferLength, IntPtr PreviousState, IntPtr ReturnLength);

    internal static string GetRuntimeRootDirectory(string? baseDirectory = null)
    {
        string root = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        return Path.Combine(root, "HidRuntime");
    }

    public static string GetRuntimeDirectory() => GetRuntimeDirectory(baseDirectory: null);

    internal static string GetRuntimeDirectory(string? baseDirectory)
    {
        return Path.Combine(
            GetRuntimeRootDirectory(baseDirectory),
            $"{FridaGadgetAssets.Version}-{FridaGadgetAssets.CurrentArchToken}-{FridaGadgetAssets.DllSha256[..12]}");
    }

    /// <summary>
    /// Returns a host-PID-isolated runtime directory inside the app directory so multiple
    /// WUDFHost.exe processes never overwrite each other's Gadget config/script or trigger
    /// cross-device reloads.
    /// </summary>
    public static string GetRuntimeDirectory(int hostPid) => GetRuntimeDirectory(hostPid, baseDirectory: null);

    internal static string GetRuntimeDirectory(int hostPid, string? baseDirectory)
    {
        if (hostPid <= 0)
            throw new ArgumentOutOfRangeException(nameof(hostPid), "Host PID must be positive.");
        return Path.Combine(GetRuntimeDirectory(baseDirectory), $"pid-{hostPid}");
    }

    public static WudfInjectResult EnsureInjected(int hostPid, int listenPort, string sessionToken) =>
        EnsureInjected(hostPid, listenPort, sessionToken, 0);

    public static WudfInjectResult EnsureInjected(int hostPid, int listenPort, string sessionToken, long reloadNonce)
    {
        if (!OperatingSystem.IsWindows())
            return new(WudfInjectResultKind.Skipped, "not_windows");
        if (!FridaGadgetAssets.IsSupportedArchitecture(RuntimeInformation.ProcessArchitecture))
            return new(WudfInjectResultKind.Skipped, "unsupported_arch");
        if (hostPid <= 0)
            return new(WudfInjectResultKind.Skipped, "invalid_pid");
        if (!BluetoothAdapterHelper.IsAdministrator())
            return new(WudfInjectResultKind.Skipped, "elevation_required");

        string? bundledDll = FridaGadgetAssets.FindBundledDllPath();
        if (bundledDll == null)
            return new(WudfInjectResultKind.Skipped, "gadget_dll_missing");

        try
        {
            if (!FridaGadgetAssets.VerifyDllHash(bundledDll, out string bundledHash))
            {
                AppLogger.Warn($"WUDFHostInjector: bundled Frida Gadget hash mismatch (actual={bundledHash})", "WudfHostInjector");
                return new(WudfInjectResultKind.Failed, "bundled_hash_mismatch", ActualHash: bundledHash);
            }

            if (!TryEnableDebugPrivilege(out int privErr))
                return new(WudfInjectResultKind.Failed, "debug_privilege_failed", privErr);

            if (!IsWudfHostProcess(hostPid, out string? actualName, out int nameErr))
            {
                AppLogger.Warn($"WUDFHostInjector: target PID {hostPid} rejected (image={actualName ?? "unknown"}, err={nameErr})", "WudfHostInjector");
                return new(WudfInjectResultKind.Failed, "target_validation_failed", nameErr);
            }

            if (!TryVerifyTargetHostArchitecture(hostPid, out int archErr))
            {
                return WudfInjectResult.ArchitectureCheckFailure(archErr);
            }

            string expectedRuntimeDir = Path.GetFullPath(GetRuntimeDirectory(hostPid));
            string expectedStagedDll = Path.Combine(expectedRuntimeDir, FridaGadgetAssets.DllFileName);
            string? loadedDllPath = TryGetLoadedModulePath(hostPid, FridaGadgetAssets.DllFileName, out int moduleErr);
            if (loadedDllPath != null && !IsMatchingLoadedGadgetPath(loadedDllPath, expectedStagedDll))
            {
                // Never adopt a Gadget loaded from an older version or a different installation directory:
                // its on_change watcher monitors that older directory, so our config would not be
                // picked up and it would keep reconnecting to a dead listener port.
                AppLogger.Warn($"WUDFHostInjector: stale Gadget loaded from {loadedDllPath} in WUDFHost PID {hostPid}, expected {expectedStagedDll}; host process must be restarted", "WudfHostInjector");
                return new(WudfInjectResultKind.Failed, "stale_gadget_loaded", LoadedModulePath: loadedDllPath);
            }
            if (loadedDllPath == null && moduleErr != 0)
                return new(WudfInjectResultKind.Failed, "module_enumeration_failed", moduleErr);

            string runtimeDir = StageRuntimeCore(bundledDll, hostPid, listenPort, sessionToken, reloadNonce, baseDirectory: null, out bool scriptUpdated);
            string stagedDll = Path.Combine(runtimeDir, FridaGadgetAssets.DllFileName);
            if (!FridaGadgetAssets.VerifyDllHash(stagedDll, out string stagedHash))
            {
                AppLogger.Warn($"WUDFHostInjector: staged Frida Gadget hash mismatch (actual={stagedHash})", "WudfHostInjector");
                return new(WudfInjectResultKind.Failed, "staged_hash_mismatch", ActualHash: stagedHash);
            }

            if (loadedDllPath != null)
            {
                string updateMessage = scriptUpdated
                    ? "script and config updated for reload"
                    : "config updated for live reconnect (script unchanged)";
                AppLogger.Info($"WUDFHostInjector: {FridaGadgetAssets.DllFileName} already loaded in WUDFHost PID {hostPid}; {updateMessage}", "WudfHostInjector");
                return new(WudfInjectResultKind.AlreadyLoaded, "already_loaded");
            }

            return InjectLibrary(hostPid, stagedDll);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"WUDFHostInjector: unexpected failure for PID {hostPid}: {ex}", "WudfHostInjector");
            return new(WudfInjectResultKind.Failed, "unexpected_error");
        }
    }

    public static bool IsHostProcessAlive(int pid) =>
        OperatingSystem.IsWindows() && pid > 0 && IsWudfHostProcess(pid, out _, out _, requireRunning: true);

    internal static bool TryReadScriptReloadNonce(string scriptPath, out long reloadNonce)
    {
        reloadNonce = 0;
        if (!File.Exists(scriptPath))
            return false;

        try
        {
            const string prefix = "const RELOAD_NONCE = ";
            foreach (string line in File.ReadLines(scriptPath))
            {
                ReadOnlySpan<char> span = line.AsSpan().Trim();
                if (!span.StartsWith(prefix, StringComparison.Ordinal))
                    continue;
                span = span[prefix.Length..];
                int semi = span.IndexOf(';');
                if (semi >= 0)
                    span = span[..semi];
                return long.TryParse(span.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out reloadNonce);
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    internal static bool IsConfigDrivenCurrentScript(string scriptPath, string configPath)
    {
        if (!File.Exists(scriptPath))
            return false;

        try
        {
            string content = File.ReadAllText(scriptPath);
            string expectedBuild = $"const SCRIPT_BUILD_ID = \"{WudfGadgetScript.ScriptBuildId}\";";
            string expectedConfigPath = $"const SCRIPT_CONFIG_PATH = {JsonSerializer.Serialize(configPath)};";
            return content.Contains(expectedBuild, StringComparison.Ordinal) &&
                   content.Contains("const SCRIPT_PORT = -1;", StringComparison.Ordinal) &&
                   content.Contains(expectedConfigPath, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Writes a disarmed config (port 0, empty token) for one host PID so an already-loaded
    /// or late-loading Gadget stops attempting loopback reconnects without affecting other
    /// active WUDFHost.exe processes. Keeps a current config-driven script untouched to avoid
    /// unnecessary on_change reloads under high-frequency shared-host traffic.
    /// </summary>
    public static void TryDisarmRuntimeConfig(int hostPid) =>
        TryDisarmRuntimeConfig(hostPid, baseDirectory: null);

    internal static void TryDisarmRuntimeConfig(int hostPid, string? baseDirectory)
    {
        if (!OperatingSystem.IsWindows() || hostPid <= 0)
            return;

        try
        {
            string runtimeDir = Path.GetFullPath(GetRuntimeDirectory(hostPid, baseDirectory));
            string configPath = Path.Combine(runtimeDir, FridaGadgetAssets.ConfigFileName);
            string scriptPath = Path.Combine(runtimeDir, FridaGadgetAssets.ScriptFileName);
            if (!Directory.Exists(runtimeDir) || (!File.Exists(configPath) && !File.Exists(scriptPath)))
                return;

            EnsureLocalServiceDirectoryReadExecute(Path.GetFullPath(GetRuntimeRootDirectory(baseDirectory)));
            EnsureLocalServiceDirectoryReadExecute(Path.GetFullPath(GetRuntimeDirectory(baseDirectory)));
            EnsureLocalServiceDirectoryReadExecute(runtimeDir);
            if (File.Exists(configPath)) EnsureLocalServiceFileReadExecute(configPath);
            if (File.Exists(scriptPath)) EnsureLocalServiceFileReadExecute(scriptPath);
            WriteTextFile(configPath, WudfGadgetScript.BuildConfigJson(0, string.Empty));
            bool scriptUpdated = false;
            if (!IsConfigDrivenCurrentScript(scriptPath, configPath))
            {
                WriteTextFile(scriptPath, WudfGadgetScript.BuildScriptSource(-1, string.Empty, 0, configPath));
                scriptUpdated = true;
            }
            EnsureLocalServiceFileReadExecute(configPath);
            EnsureLocalServiceFileReadExecute(scriptPath);
            string statusMessage = scriptUpdated
                ? "disarmed runtime config and script"
                : "disarmed runtime config (script unchanged)";
            AppLogger.Info($"WUDFHostInjector: {statusMessage} for PID {hostPid} in {runtimeDir}", "WudfHostInjector");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"WUDFHostInjector: failed to disarm runtime config for PID {hostPid}: {ex}", "WudfHostInjector");
        }
    }

    internal static bool IsMatchingLoadedGadgetPath(string loadedDllPath, string expectedStagedDll)
    {
        if (string.IsNullOrWhiteSpace(loadedDllPath) || string.IsNullOrWhiteSpace(expectedStagedDll))
            return false;

        return string.Equals(
            NormalizeModulePath(loadedDllPath),
            NormalizeModulePath(expectedStagedDll),
            StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeModulePath(string path)
    {
        string trimmed = path.Trim();
        if (trimmed.StartsWith(@"\\?\", StringComparison.Ordinal))
            trimmed = trimmed[4..];
        try { trimmed = Path.GetFullPath(trimmed); }
        catch { }
        return trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    internal static string StageRuntime(string bundledDll, int hostPid, int listenPort, string sessionToken, long reloadNonce, string? baseDirectory = null) =>
        StageRuntimeCore(bundledDll, hostPid, listenPort, sessionToken, reloadNonce, baseDirectory, out _);

    private static string StageRuntimeCore(string bundledDll, int hostPid, int listenPort, string sessionToken, long reloadNonce, string? baseDirectory, out bool scriptUpdated)
    {
        string runtimeRoot = Path.GetFullPath(GetRuntimeRootDirectory(baseDirectory));
        Directory.CreateDirectory(runtimeRoot);
        if (OperatingSystem.IsWindows())
            EnsureLocalServiceDirectoryReadExecute(runtimeRoot);

        string baseDir = Path.GetFullPath(GetRuntimeDirectory(baseDirectory));
        Directory.CreateDirectory(baseDir);
        if (OperatingSystem.IsWindows())
        {
            EnsureLocalServiceDirectoryReadExecute(baseDir);
            TryCleanupExitedHostDirectories(baseDir, hostPid);
        }

        string runtimeDir = Path.GetFullPath(GetRuntimeDirectory(hostPid, baseDirectory));
        Directory.CreateDirectory(runtimeDir);
        if (OperatingSystem.IsWindows())
            EnsureLocalServiceDirectoryReadExecute(runtimeDir);

        string dllPath = Path.Combine(runtimeDir, FridaGadgetAssets.DllFileName);
        if (!File.Exists(dllPath) || !FridaGadgetAssets.VerifyDllHash(dllPath, out _))
        {
            string tmp = $"{dllPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.Copy(bundledDll, tmp, overwrite: true);
                if (OperatingSystem.IsWindows())
                    EnsureLocalServiceFileReadExecute(tmp);
                File.Move(tmp, dllPath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        if (OperatingSystem.IsWindows())
            EnsureLocalServiceFileReadExecute(dllPath);

        string configPath = Path.Combine(runtimeDir, FridaGadgetAssets.ConfigFileName);
        string scriptPath = Path.Combine(runtimeDir, FridaGadgetAssets.ScriptFileName);
        if (OperatingSystem.IsWindows())
        {
            if (File.Exists(configPath)) EnsureLocalServiceFileReadExecute(configPath);
            if (File.Exists(scriptPath)) EnsureLocalServiceFileReadExecute(scriptPath);
        }

        // A new app session resets its in-memory reload nonce to 0 while keeping the existing
        // config-driven script (which may retain RELOAD_NONCE >= 1 from an earlier session).
        // Ensure an explicit reload request always writes a strictly distinct nonce so
        // WriteTextFile does not no-op on identical bytes and Frida on_change=reload fires.
        long effectiveReloadNonce = reloadNonce;
        if (reloadNonce > 0 && TryReadScriptReloadNonce(scriptPath, out long existingNonce) && existingNonce >= effectiveReloadNonce)
        {
            effectiveReloadNonce = existingNonce < long.MaxValue ? existingNonce + 1 : 1;
        }

        WriteTextFile(
            configPath,
            WudfGadgetScript.BuildConfigJson(listenPort, sessionToken, effectiveReloadNonce));

        bool shouldWriteScript = effectiveReloadNonce > 0 || !IsConfigDrivenCurrentScript(scriptPath, configPath);
        scriptUpdated = shouldWriteScript;
        if (shouldWriteScript)
        {
            WriteTextFile(
                scriptPath,
                WudfGadgetScript.BuildScriptSource(-1, string.Empty, effectiveReloadNonce, configPath));
        }

        if (OperatingSystem.IsWindows())
        {
            EnsureLocalServiceFileReadExecute(configPath);
            EnsureLocalServiceFileReadExecute(scriptPath);
        }

        return runtimeDir;
    }

    [SupportedOSPlatform("windows")]
    internal static bool HasLocalServiceReadExecute(DirectorySecurity security, bool requireInheritance = false) =>
        HasLocalServiceReadExecute(security, requireInheritance, out _);

    [SupportedOSPlatform("windows")]
    internal static bool HasLocalServiceReadExecute(DirectorySecurity security, bool requireInheritance, out bool hasDeny)
    {
        SecurityIdentifier localServiceSid = GetLocalServiceSid();
        const InheritanceFlags requiredInheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        bool allowed = false;
        hasDeny = false;

        foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.IdentityReference is not SecurityIdentifier sid || sid != localServiceSid)
                continue;

            if (rule.AccessControlType == AccessControlType.Deny &&
                (rule.FileSystemRights & FileSystemRights.ReadAndExecute) != 0 &&
                (rule.PropagationFlags & PropagationFlags.InheritOnly) == 0)
            {
                hasDeny = true;
                return false;
            }

            if (rule.AccessControlType != AccessControlType.Allow)
                continue;
            if ((rule.PropagationFlags & PropagationFlags.InheritOnly) != 0)
                continue;
            if ((rule.FileSystemRights & FileSystemRights.ReadAndExecute) != FileSystemRights.ReadAndExecute)
                continue;
            if (requireInheritance &&
                ((rule.InheritanceFlags & requiredInheritance) != requiredInheritance ||
                 (rule.PropagationFlags & PropagationFlags.NoPropagateInherit) != 0))
                continue;

            allowed = true;
        }

        return allowed;
    }

    [SupportedOSPlatform("windows")]
    internal static bool HasLocalServiceReadExecute(FileSecurity security) =>
        HasLocalServiceReadExecute(security, out _);

    [SupportedOSPlatform("windows")]
    internal static bool HasLocalServiceReadExecute(FileSecurity security, out bool hasDeny)
    {
        SecurityIdentifier localServiceSid = GetLocalServiceSid();
        bool allowed = false;
        hasDeny = false;

        foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.IdentityReference is not SecurityIdentifier sid || sid != localServiceSid)
                continue;

            if (rule.AccessControlType == AccessControlType.Deny &&
                (rule.FileSystemRights & FileSystemRights.ReadAndExecute) != 0)
            {
                hasDeny = true;
                return false;
            }

            if (rule.AccessControlType == AccessControlType.Allow &&
                (rule.FileSystemRights & FileSystemRights.ReadAndExecute) == FileSystemRights.ReadAndExecute)
            {
                allowed = true;
            }
        }

        return allowed;
    }

    [SupportedOSPlatform("windows")]
    internal static void EnsureLocalServiceDirectoryReadExecute(string path)
    {
        try
        {
            var dirInfo = new DirectoryInfo(path);
            DirectorySecurity security = dirInfo.GetAccessControl(AccessControlSections.Access);
            if (HasLocalServiceReadExecute(security, requireInheritance: true, out bool hasDeny))
                return;
            if (hasDeny)
            {
                AppLogger.Warn($"WUDFHostInjector: explicit LOCAL SERVICE deny ACE on directory {path} blocks ReadAndExecute; skipping ineffective allow rule", "WudfHostInjector");
                return;
            }

            security.AddAccessRule(new FileSystemAccessRule(
                GetLocalServiceSid(),
                FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            dirInfo.SetAccessControl(security);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"WUDFHostInjector: failed to grant LOCAL SERVICE read/execute ACL on directory {path}: {ex.Message}", "WudfHostInjector");
        }
    }

    [SupportedOSPlatform("windows")]
    internal static void EnsureLocalServiceFileReadExecute(string path)
    {
        try
        {
            var fileInfo = new FileInfo(path);
            FileSecurity security = fileInfo.GetAccessControl(AccessControlSections.Access);
            if (HasLocalServiceReadExecute(security, out bool hasDeny))
                return;
            if (hasDeny)
            {
                AppLogger.Warn($"WUDFHostInjector: explicit LOCAL SERVICE deny ACE on file {path} blocks ReadAndExecute; skipping ineffective allow rule", "WudfHostInjector");
                return;
            }

            security.AddAccessRule(new FileSystemAccessRule(
                GetLocalServiceSid(),
                FileSystemRights.ReadAndExecute,
                AccessControlType.Allow));
            fileInfo.SetAccessControl(security);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"WUDFHostInjector: failed to grant LOCAL SERVICE read/execute ACL on file {path}: {ex.Message}", "WudfHostInjector");
        }
    }

    [SupportedOSPlatform("windows")]
    private static void TryCleanupExitedHostDirectories(string baseDir, int activePid)
    {
        try
        {
            foreach (string dir in Directory.EnumerateDirectories(baseDir, "pid-*"))
            {
                string name = Path.GetFileName(dir);
                if (!int.TryParse(name.AsSpan(4), out int oldPid) || oldPid <= 0 || oldPid == activePid)
                    continue;
                // Only remove directories for confirmed non-existent PIDs (ERROR_INVALID_PARAMETER);
                // skip deletion on transient errors or ERROR_ACCESS_DENIED.
                if (IsWudfHostProcess(oldPid, out _, out int pidErr) || pidErr != ERROR_INVALID_PARAMETER)
                    continue;
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }
        catch { }
    }

    private static void WriteTextFile(string targetPath, string content)
    {
        byte[] encoded = Encoding.UTF8.GetBytes(content);
        if (File.Exists(targetPath))
        {
            try
            {
                if (File.ReadAllBytes(targetPath).AsSpan().SequenceEqual(encoded))
                    return;
            }
            catch { }
        }

        string tmp = $"{targetPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tmp, encoded);
            if (OperatingSystem.IsWindows())
                EnsureLocalServiceFileReadExecute(tmp);
            File.Move(tmp, targetPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool TryEnableDebugPrivilege(out int win32Error)
    {
        win32Error = 0;
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out IntPtr token))
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        try
        {
            if (!LookupPrivilegeValueW(null, "SeDebugPrivilege", out LUID luid))
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }

            var privileges = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Privileges = new LUID_AND_ATTRIBUTES { Luid = luid, Attributes = SE_PRIVILEGE_ENABLED }
            };

            if (!AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero))
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }

            int err = Marshal.GetLastWin32Error();
            if (err == ERROR_NOT_ALL_ASSIGNED)
            {
                win32Error = err;
                return false;
            }
            return true;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    internal static bool IsTargetHostArchitectureCompatible(
        Architecture currentProcessArch,
        ushort targetProcessMachine,
        ushort targetNativeMachine)
    {
        ushort expectedMachine = HidOverGattLayouts.ExpectedPeMachine(currentProcessArch);
        if (expectedMachine == 0)
            return false;

        ushort effectiveMachine = targetProcessMachine != 0 ? targetProcessMachine : targetNativeMachine;
        return effectiveMachine == expectedMachine;
    }

    [SupportedOSPlatform("windows")]
    private static bool TryVerifyTargetHostArchitecture(int pid, out int win32Error)
    {
        win32Error = 0;
        IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (process == IntPtr.Zero)
        {
            win32Error = Marshal.GetLastWin32Error();
            AppLogger.Warn($"WUDFHostInjector: cannot open PID {pid} for architecture check (err={win32Error})", "WudfHostInjector");
            return false;
        }

        try
        {
            if (!IsWow64Process2(process, out ushort processMachine, out ushort nativeMachine))
            {
                win32Error = Marshal.GetLastWin32Error();
                AppLogger.Warn($"WUDFHostInjector: IsWow64Process2 failed for PID {pid} (err={win32Error})", "WudfHostInjector");
                return false;
            }

            if (!IsTargetHostArchitectureCompatible(RuntimeInformation.ProcessArchitecture, processMachine, nativeMachine))
            {
                ushort effective = processMachine != 0 ? processMachine : nativeMachine;
                AppLogger.Warn(
                    $"WUDFHostInjector: target WUDFHost PID {pid} architecture mismatch (target={HidOverGattLayouts.FormatPeMachine(effective)}, app={FridaGadgetAssets.CurrentArchToken})",
                    "WudfHostInjector");
                return false;
            }
            return true;
        }
        catch (EntryPointNotFoundException)
        {
            // Pre-Windows 10 1511 has no ARM64 Windows; allow native x64 hosts.
            return RuntimeInformation.ProcessArchitecture == Architecture.X64;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsWudfHostProcess(int pid, out string? imageName, out int win32Error, bool requireRunning = false)
    {
        imageName = null;
        win32Error = 0;
        IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (process == IntPtr.Zero)
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        try
        {
            var sb = new StringBuilder(1024);
            uint size = (uint)sb.Capacity;
            if (!QueryFullProcessImageNameW(process, 0, sb, ref size))
            {
                win32Error = Marshal.GetLastWin32Error();
                return false;
            }
            string actualPath = Path.GetFullPath(sb.ToString());
            string expectedPath = Path.GetFullPath(Path.Combine(Environment.SystemDirectory, "WUDFHost.exe"));
            imageName = actualPath;
            if (!string.Equals(actualPath, expectedPath, StringComparison.OrdinalIgnoreCase))
                return false;

            if (requireRunning)
            {
                if (!GetExitCodeProcess(process, out uint exitCode))
                {
                    win32Error = Marshal.GetLastWin32Error();
                    return false;
                }
                if (exitCode != STILL_ACTIVE)
                    return false;
            }

            return true;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsModuleLoaded(int pid, string moduleName) =>
        TryGetLoadedModulePath(pid, moduleName, out _) != null;

    /// <summary>
    /// Returns the full path of a loaded module in the target process, or null when the module
    /// is not present or the snapshot could not be taken (win32Error is set in the latter case).
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static string? TryGetLoadedModulePath(int pid, string moduleName, out int win32Error)
    {
        win32Error = 0;
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, (uint)pid);
        if (snap == new IntPtr(-1))
        {
            win32Error = Marshal.GetLastWin32Error();
            return null;
        }

        try
        {
            var entry = new MODULEENTRY32W { dwSize = (uint)Marshal.SizeOf<MODULEENTRY32W>() };
            if (!Module32FirstW(snap, ref entry))
            {
                win32Error = Marshal.GetLastWin32Error();
                return null;
            }

            do
            {
                if (string.Equals(entry.szModule, moduleName, StringComparison.OrdinalIgnoreCase))
                    return NormalizeModulePath(entry.szExePath);
            } while (Module32NextW(snap, ref entry));

            int nextErr = Marshal.GetLastWin32Error();
            if (nextErr != 0 && nextErr != ERROR_NO_MORE_FILES)
                win32Error = nextErr;

            return null;
        }
        finally
        {
            CloseHandle(snap);
        }
    }

    [SupportedOSPlatform("windows")]
    private static WudfInjectResult InjectLibrary(int pid, string dllPath)
    {
        uint rights = PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION | PROCESS_VM_OPERATION | PROCESS_VM_WRITE | PROCESS_VM_READ;
        IntPtr process = OpenProcess(rights, false, (uint)pid);
        if (process == IntPtr.Zero)
            return new(WudfInjectResultKind.Failed, "open_process_failed", Marshal.GetLastWin32Error());

        IntPtr remotePath = IntPtr.Zero;
        IntPtr thread = IntPtr.Zero;
        bool threadCompleted = false;
        bool cleanupDeferred = false;

        try
        {
            byte[] encoded = Encoding.Unicode.GetBytes(Path.GetFullPath(dllPath) + "\0");
            remotePath = VirtualAllocEx(process, IntPtr.Zero, (nuint)encoded.Length, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (remotePath == IntPtr.Zero)
                return new(WudfInjectResultKind.Failed, "remote_alloc_failed", Marshal.GetLastWin32Error());

            if (!WriteProcessMemory(process, remotePath, encoded, (nuint)encoded.Length, out nuint written) ||
                written != (nuint)encoded.Length)
            {
                return new(WudfInjectResultKind.Failed, "remote_write_failed", Marshal.GetLastWin32Error());
            }

            IntPtr kernel32 = GetModuleHandleW("kernel32.dll");
            if (kernel32 == IntPtr.Zero)
                return new(WudfInjectResultKind.Failed, "kernel32_lookup_failed", Marshal.GetLastWin32Error());

            IntPtr loadLibrary = GetProcAddress(kernel32, "LoadLibraryW");
            if (loadLibrary == IntPtr.Zero)
                return new(WudfInjectResultKind.Failed, "loadlibrary_lookup_failed", Marshal.GetLastWin32Error());

            thread = CreateRemoteThread(process, IntPtr.Zero, 0, loadLibrary, remotePath, 0, out _);
            if (thread == IntPtr.Zero)
                return new(WudfInjectResultKind.Failed, "create_remote_thread_failed", Marshal.GetLastWin32Error());

            uint waitResult = WaitForSingleObject(thread, 20_000);
            if (waitResult == WAIT_TIMEOUT)
            {
                // Transfer handle and buffer ownership to a bounded background waiter so we never
                // cause a remote use-after-free while still reclaiming memory once LoadLibraryW returns.
                AppLogger.Warn($"WUDFHostInjector: LoadLibraryW timed out after 20000ms for PID {pid}; deferring remote buffer release", "WudfHostInjector");
                IntPtr deferredProcess = process;
                IntPtr deferredThread = thread;
                IntPtr deferredPath = remotePath;
                cleanupDeferred = true;
                _ = Task.Run(() => ReclaimDeferredInjection(pid, deferredProcess, deferredThread, deferredPath));
                return new(WudfInjectResultKind.Failed, "remote_load_timeout");
            }
            if (waitResult == WAIT_FAILED || waitResult != WAIT_OBJECT_0)
                return new(WudfInjectResultKind.Failed, "remote_wait_failed", Marshal.GetLastWin32Error());

            threadCompleted = true;
            // GetExitCodeThread returns a 32-bit DWORD, which truncates the 64-bit HMODULE on x64;
            // if the low 32 bits happen to be 0, confirm via module snapshot before declaring failure.
            if (!GetExitCodeThread(thread, out uint exitCode) ||
                (exitCode == 0 && !IsModuleLoaded(pid, FridaGadgetAssets.DllFileName)))
                return new(WudfInjectResultKind.Failed, "remote_load_returned_null", (int)exitCode);

            AppLogger.Info($"WUDFHostInjector: successfully injected {FridaGadgetAssets.DllFileName} into WUDFHost PID {pid}", "WudfHostInjector");
            return new(WudfInjectResultKind.Injected, "injected");
        }
        finally
        {
            if (!cleanupDeferred)
            {
                if (thread != IntPtr.Zero) CloseHandle(thread);
                // Avoid freeing remote memory if LoadLibraryW may still be reading it.
                if (remotePath != IntPtr.Zero && (thread == IntPtr.Zero || threadCompleted))
                    VirtualFreeEx(process, remotePath, 0, MEM_RELEASE);
                CloseHandle(process);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ReclaimDeferredInjection(int pid, IntPtr process, IntPtr thread, IntPtr remotePath)
    {
        try
        {
            uint waitResult = WaitForSingleObject(thread, 300_000);
            if (waitResult == WAIT_OBJECT_0)
            {
                bool freed = VirtualFreeEx(process, remotePath, 0, MEM_RELEASE);
                AppLogger.Info($"WUDFHostInjector: deferred remote LoadLibraryW completed for PID {pid} (freed={freed})", "WudfHostInjector");
            }
            else
            {
                AppLogger.Warn($"WUDFHostInjector: deferred remote LoadLibraryW still incomplete for PID {pid} (wait=0x{waitResult:X}); leaving remote buffer unfreed", "WudfHostInjector");
            }
        }
        finally
        {
            CloseHandle(thread);
            CloseHandle(process);
        }
    }
}
