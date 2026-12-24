// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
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
    string? ActualHash = null)
{
    public bool Succeeded => Kind is WudfInjectResultKind.Injected or WudfInjectResultKind.AlreadyLoaded;
}

/// <summary>
/// Stages the verified Frida Gadget DLL/config/script into a hardened Program Files directory
/// and injects it into the validated target WUDFHost.exe process (x64 elevated only).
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
    private const uint WAIT_FAILED = 0xFFFFFFFF;
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;
    private const int ERROR_NOT_ALL_ASSIGNED = 1300;
    private const int ERROR_INVALID_PARAMETER = 87;
    private const uint TH32CS_SNAPMODULE = 0x00000008;
    private const uint TH32CS_SNAPMODULE32 = 0x00000010;

    private static readonly SecurityIdentifier LocalServiceSid = new("S-1-5-19");
    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier AdminsSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);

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
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Module32FirstW(IntPtr hSnapshot, ref MODULEENTRY32W lpme);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool Module32NextW(IntPtr hSnapshot, ref MODULEENTRY32W lpme);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr ProcessHandle, uint DesiredAccess, out IntPtr TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr TokenHandle, bool DisableAllPrivileges,
        ref TOKEN_PRIVILEGES NewState, uint BufferLength, IntPtr PreviousState, IntPtr ReturnLength);

    public static string GetProtectedRuntimeDirectory()
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return Path.Combine(
            programFiles,
            "RemoteBuddy",
            "HidRuntime",
            $"{FridaGadgetAssets.Version}-x64-{FridaGadgetAssets.DllSha256[..12]}");
    }

    /// <summary>
    /// Returns a host-PID-isolated runtime directory so multiple WUDFHost.exe processes
    /// never overwrite each other's Gadget config/script or trigger cross-device reloads.
    /// </summary>
    public static string GetProtectedRuntimeDirectory(int hostPid)
    {
        if (hostPid <= 0)
            throw new ArgumentOutOfRangeException(nameof(hostPid), "Host PID must be positive.");
        return Path.Combine(GetProtectedRuntimeDirectory(), $"pid-{hostPid}");
    }

    public static WudfInjectResult EnsureInjected(int hostPid, int listenPort, string sessionToken) =>
        EnsureInjected(hostPid, listenPort, sessionToken, 0);

    public static WudfInjectResult EnsureInjected(int hostPid, int listenPort, string sessionToken, long reloadNonce)
    {
        if (!OperatingSystem.IsWindows())
            return new(WudfInjectResultKind.Skipped, "not_windows");
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64)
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

            string runtimeDir = StageProtectedRuntime(bundledDll, hostPid, listenPort, sessionToken, reloadNonce);
            string stagedDll = Path.Combine(runtimeDir, FridaGadgetAssets.DllFileName);
            if (!FridaGadgetAssets.VerifyDllHash(stagedDll, out string stagedHash))
            {
                AppLogger.Warn($"WUDFHostInjector: staged Frida Gadget hash mismatch (actual={stagedHash})", "WudfHostInjector");
                return new(WudfInjectResultKind.Failed, "staged_hash_mismatch", ActualHash: stagedHash);
            }

            if (IsModuleLoaded(hostPid, FridaGadgetAssets.DllFileName))
            {
                AppLogger.Info($"WUDFHostInjector: {FridaGadgetAssets.DllFileName} already loaded in WUDFHost PID {hostPid}; config updated for reload", "WudfHostInjector");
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

    /// <summary>
    /// Writes a disarmed config and script (port 0, empty token) for one host PID so an
    /// already-loaded or late-loading Gadget reloads via on_change and stops attempting
    /// loopback reconnects without affecting other active WUDFHost.exe processes.
    /// </summary>
    public static void TryDisarmRuntimeConfig(int hostPid)
    {
        if (!OperatingSystem.IsWindows() || hostPid <= 0)
            return;

        try
        {
            string runtimeDir = Path.GetFullPath(GetProtectedRuntimeDirectory(hostPid));
            string configPath = Path.Combine(runtimeDir, FridaGadgetAssets.ConfigFileName);
            string scriptPath = Path.Combine(runtimeDir, FridaGadgetAssets.ScriptFileName);
            if (!Directory.Exists(runtimeDir) || (!File.Exists(configPath) && !File.Exists(scriptPath)))
                return;

            string programFiles = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            AssertNoReparsePoints(runtimeDir, programFiles);
            WriteProtectedText(configPath, WudfGadgetScript.BuildConfigJson(0, string.Empty));
            WriteProtectedText(scriptPath, WudfGadgetScript.BuildScriptSource(0, string.Empty));
            AppLogger.Info($"WUDFHostInjector: disarmed runtime config and script for PID {hostPid} in {runtimeDir}", "WudfHostInjector");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"WUDFHostInjector: failed to disarm runtime config for PID {hostPid}: {ex}", "WudfHostInjector");
        }
    }

    [SupportedOSPlatform("windows")]
    private static string StageProtectedRuntime(string bundledDll, int hostPid, int listenPort, string sessionToken, long reloadNonce)
    {
        string programFiles = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        string baseDir = Path.GetFullPath(GetProtectedRuntimeDirectory());
        Directory.CreateDirectory(baseDir);
        AssertNoReparsePoints(baseDir, programFiles);
        ApplyDirectoryAcl(baseDir);
        TryCleanupExitedHostDirectories(baseDir, hostPid);

        string runtimeDir = Path.GetFullPath(GetProtectedRuntimeDirectory(hostPid));
        Directory.CreateDirectory(runtimeDir);
        AssertNoReparsePoints(runtimeDir, programFiles);
        ApplyDirectoryAcl(runtimeDir);

        string dllPath = Path.Combine(runtimeDir, FridaGadgetAssets.DllFileName);
        if (!File.Exists(dllPath) || !FridaGadgetAssets.VerifyDllHash(dllPath, out _))
        {
            string tmp = $"{dllPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.Copy(bundledDll, tmp, overwrite: true);
                ApplyFileAcl(tmp);
                File.Move(tmp, dllPath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
        ApplyFileAcl(dllPath);

        WriteProtectedText(
            Path.Combine(runtimeDir, FridaGadgetAssets.ConfigFileName),
            WudfGadgetScript.BuildConfigJson(listenPort, sessionToken, reloadNonce));
        WriteProtectedText(
            Path.Combine(runtimeDir, FridaGadgetAssets.ScriptFileName),
            WudfGadgetScript.BuildScriptSource(listenPort, sessionToken, reloadNonce));

        return runtimeDir;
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

    [SupportedOSPlatform("windows")]
    private static void WriteProtectedText(string targetPath, string content)
    {
        byte[] encoded = Encoding.UTF8.GetBytes(content);
        if (File.Exists(targetPath))
        {
            try
            {
                if (File.ReadAllBytes(targetPath).AsSpan().SequenceEqual(encoded))
                {
                    ApplyFileAcl(targetPath);
                    return;
                }
            }
            catch { }
        }

        string tmp = $"{targetPath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(tmp, encoded);
            ApplyFileAcl(tmp);
            File.Move(tmp, targetPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void AssertNoReparsePoints(string path, string trustedRoot)
    {
        string current = Path.GetFullPath(path);
        string root = Path.GetFullPath(trustedRoot).TrimEnd(Path.DirectorySeparatorChar);
        while (!string.IsNullOrEmpty(current) && current.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            var attrs = File.GetAttributes(current);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException($"Reparse point rejected in runtime path: {current}");
            if (string.Equals(current.TrimEnd(Path.DirectorySeparatorChar), root, StringComparison.OrdinalIgnoreCase))
                break;
            current = Path.GetDirectoryName(current) ?? string.Empty;
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ApplyDirectoryAcl(string path)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(AdminsSid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(LocalServiceSid, FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).SetAccessControl(security);
    }

    [SupportedOSPlatform("windows")]
    private static void ApplyFileAcl(string path)
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(SystemSid, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(AdminsSid, FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(LocalServiceSid, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        new FileInfo(path).SetAccessControl(security);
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

    [SupportedOSPlatform("windows")]
    private static bool IsWudfHostProcess(int pid, out string? imageName, out int win32Error)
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
            return string.Equals(actualPath, expectedPath, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CloseHandle(process);
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsModuleLoaded(int pid, string moduleName)
    {
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, (uint)pid);
        if (snap == new IntPtr(-1))
            return false;

        try
        {
            var entry = new MODULEENTRY32W { dwSize = (uint)Marshal.SizeOf<MODULEENTRY32W>() };
            if (!Module32FirstW(snap, ref entry))
                return false;

            do
            {
                if (string.Equals(entry.szModule, moduleName, StringComparison.OrdinalIgnoreCase))
                    return true;
            } while (Module32NextW(snap, ref entry));
        }
        finally
        {
            CloseHandle(snap);
        }

        return false;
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
