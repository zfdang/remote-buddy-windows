// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Security.Principal;
using Microsoft.Win32;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Core.Localization;

namespace RemoteBuddy.Platform.Windows.Bluetooth;

/// <summary>
/// Helper to detect, verify permissions, and restart the Windows Bluetooth hardware adapter (PnP device).
/// </summary>
public static class BluetoothAdapterHelper
{
    public static Func<Task<(bool Success, string Message)>>? CustomRestartHandler { get; set; }
    internal static Func<bool> IsAdministratorForTest { get; set; } = IsAdministrator;
    internal static Func<List<string>> GetBluetoothAdapterInstanceIdsForTest { get; set; } = GetBluetoothAdapterInstanceIds;
    internal static Func<string, bool, Task<bool>> RestartAdapterPnpForTest { get; set; } = TryRestartAdapterPnpAsync;

    public static bool IsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static void OpenDeviceManager()
    {
        try
        {
            Process.Start(new ProcessStartInfo("devmgmt.msc") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to open Device Manager: {ex.Message}", "BluetoothAdapterHelper");
        }
    }

    public const string ElevationRelaunchArgument = "--elevation-relaunch";
    public const string OnboardingResumeArgumentPrefix = "--onboarding-resume=";

    public static bool RestartAppAsAdministrator() => RestartAppAsAdministrator((Guid?)null, null);

    public static bool RestartAppAsAdministrator(Guid? onboardingDraftId) =>
        RestartAppAsAdministrator(onboardingDraftId, null);

    internal static ProcessStartInfo BuildElevationRelaunchStartInfo(
        string exePath,
        Guid? onboardingDraftId,
        IEnumerable<string>? launchArgs)
    {
        var args = new List<string> { ElevationRelaunchArgument };
        foreach (string arg in launchArgs ?? [])
        {
            if (string.IsNullOrWhiteSpace(arg) ||
                string.Equals(arg, ElevationRelaunchArgument, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            args.Add(arg);
        }
        if (onboardingDraftId is { } id)
            args.Add(OnboardingResumeArgumentPrefix + id.ToString("N"));

        // ProcessStartInfo.ArgumentList is silently ignored when UseShellExecute is true.
        return new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = string.Join(" ", args.Select(QuoteWindowsArgument)),
            UseShellExecute = true,
            Verb = "runas"
        };
    }

    internal static string QuoteWindowsArgument(string value)
    {
        if (value.Length == 0) return "\"\"";
        var sb = new System.Text.StringBuilder(value.Length + 2);
        sb.Append('"');
        int backslashes = 0;
        foreach (char c in value)
        {
            if (c == '\\')
            {
                backslashes++;
                sb.Append('\\');
            }
            else if (c == '"')
            {
                sb.Append('\\', backslashes + 1);
                sb.Append('"');
                backslashes = 0;
            }
            else
            {
                backslashes = 0;
                sb.Append(c);
            }
        }
        sb.Append('\\', backslashes);
        sb.Append('"');
        return sb.ToString();
    }

    internal static string ResolveSystemExecutable(string relativePath)
    {
        string systemDir = Environment.SystemDirectory;
        return string.IsNullOrWhiteSpace(systemDir)
            ? Path.GetFileName(relativePath)
            : Path.Combine(systemDir, relativePath);
    }

    public static bool RestartAppAsAdministrator(Guid? onboardingDraftId, IEnumerable<string>? launchArgs)
    {
        try
        {
            string exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
            if (string.IsNullOrEmpty(exePath)) return false;

            var psi = BuildElevationRelaunchStartInfo(exePath, onboardingDraftId, launchArgs);
            return Process.Start(psi) != null;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Failed to restart app as administrator: {ex.Message}", "BluetoothAdapterHelper");
            return false;
        }
    }

    public static bool IsValidPnpInstanceId(string? instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || instanceId.Length > 256 || instanceId.EndsWith('\\'))
            return false;

        foreach (char ch in instanceId)
        {
            bool valid = ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9')
                or '\\' or '_' or '&' or '-' or '{' or '}' or '.' or ':' or '#';
            if (!valid) return false;
        }
        return true;
    }

    public static List<string> GetBluetoothAdapterInstanceIds()
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Check registry under Services for Enum entries (BTHUSB, BthMini, IBTUSB, RtkBtfilter, etc.)
        string[] services = ["BTHUSB", "BthMini", "IBTUSB", "RtkBtfilter"];
        foreach (var svc in services)
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{svc}\Enum");
                if (key != null)
                {
                    int count = Convert.ToInt32(key.GetValue("Count", 0));
                    for (int i = 0; i < count; i++)
                    {
                        string? id = key.GetValue(i.ToString())?.ToString()?.Trim();
                        if (IsValidPnpInstanceId(id))
                        {
                            result.Add(id!);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Debug($"Failed to read registry enum for {svc}: {ex.Message}", "BluetoothAdapterHelper");
            }
        }

        // 2. Fall back to PowerShell query if registry did not yield instances
        if (result.Count == 0)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = ResolveSystemExecutable(Path.Combine("WindowsPowerShell", "v1.0", "powershell.exe")),
                    Arguments = "-NoProfile -Command \"(Get-PnpDevice -Class Bluetooth | Where-Object { $_.InstanceId -match '^(USB|PCI)' }).InstanceId\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var proc = Process.Start(psi);
                if (proc != null)
                {
                    using var cts = new CancellationTokenSource(5000);
                    var stdoutTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
                    var stderrTask = proc.StandardError.ReadToEndAsync(cts.Token);
                    try
                    {
                        proc.WaitForExitAsync(cts.Token).GetAwaiter().GetResult();
                        string output = stdoutTask.GetAwaiter().GetResult();
                        _ = stderrTask.GetAwaiter().GetResult();
                        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                        {
                            string trimmed = line.Trim();
                            if (IsValidPnpInstanceId(trimmed))
                            {
                                result.Add(trimmed);
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        AppLogger.Warn("Timed out querying Bluetooth adapters via PowerShell", "BluetoothAdapterHelper");
                        try { proc.Kill(entireProcessTree: true); } catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Failed to query Bluetooth adapters via PowerShell: {ex.Message}", "BluetoothAdapterHelper");
            }
        }

        return result.ToList();
    }

    private static readonly SemaphoreSlim RestartGate = new(1);

    public static async Task<(bool Success, string Message)> RestartBluetoothAdapterAsync()
    {
        if (!await RestartGate.WaitAsync(0)) return (false, AppLocalization.Get("Platform_Bt_RestartInProgress"));
        try { return await RestartBluetoothAdapterCoreAsync(); }
        finally { RestartGate.Release(); }
    }

    private static async Task<(bool Success, string Message)> RestartBluetoothAdapterCoreAsync()
    {
        if (CustomRestartHandler != null)
        {
            return await CustomRestartHandler();
        }

        var adapterIds = GetBluetoothAdapterInstanceIdsForTest();
        if (adapterIds.Count == 0)
        {
            return (false, AppLocalization.Get("Platform_Bt_NoAdapter"));
        }

        bool isAdmin = IsAdministratorForTest();
        AppLogger.Info($"RestartBluetoothAdapterAsync: Found {adapterIds.Count} adapter(s). IsAdmin={isAdmin}", "BluetoothAdapterHelper");

        bool anySuccess = false;
        foreach (var id in adapterIds)
        {
            try
            {
                AppLogger.Info($"Attempting to restart Bluetooth adapter device: {id}", "BluetoothAdapterHelper");
                bool ok = await RestartAdapterPnpForTest(id, isAdmin);
                if (ok)
                {
                    anySuccess = true;
                    AppLogger.Info($"Successfully cycled Bluetooth adapter device: {id}", "BluetoothAdapterHelper");
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"Exception restarting Bluetooth adapter {id}", ex, "BluetoothAdapterHelper");
            }
        }

        if (anySuccess)
        {
            return (true, AppLocalization.Get("Platform_Bt_RestartedOk"));
        }
        else
        {
            return (false, isAdmin
                ? AppLocalization.Get("Platform_Bt_RestartFailedAdmin")
                : AppLocalization.Get("Platform_Bt_RestartFailedNeedAdmin"));
        }
    }

    internal static string BuildPowerShellCycleScript(string instanceId) =>
        $"$ErrorActionPreference = 'Stop'; $disableErr = $null; try {{ Disable-PnpDevice -InstanceId '{instanceId}' -Confirm:$false }} catch {{ $disableErr = $_ }} finally {{ Start-Sleep -Milliseconds 800; Enable-PnpDevice -InstanceId '{instanceId}' -Confirm:$false }}; if ($null -ne $disableErr) {{ throw $disableErr }}";

    internal static string BuildPowerShellServiceFallbackScript(string instanceId) =>
        $"$ErrorActionPreference = 'Stop'; Enable-PnpDevice -InstanceId '{instanceId}' -Confirm:$false -ErrorAction SilentlyContinue; Restart-Service bthserv -Force";

    private static async Task<bool> TryRestartAdapterPnpAsync(string id, bool isAdmin)
    {
        if (!IsValidPnpInstanceId(id))
        {
            AppLogger.Warn($"Rejected invalid PnP instance ID: '{id}'", "BluetoothAdapterHelper");
            return false;
        }

        string pnputilPath = ResolveSystemExecutable("pnputil.exe");
        string powershellPath = ResolveSystemExecutable(Path.Combine("WindowsPowerShell", "v1.0", "powershell.exe"));

        // 1. Try pnputil /restart-device
        int code = await RunCommandAsync(pnputilPath, $"/restart-device \"{id}\"", isAdmin);
        if (code == 0) return true;

        AppLogger.Info($"pnputil /restart-device returned exit code {code}. Trying disable-device then enable-device...", "BluetoothAdapterHelper");

        // 2. Try pnputil /disable-device then /enable-device
        int disableCode = await RunCommandAsync(pnputilPath, $"/disable-device \"{id}\"", isAdmin);
        await Task.Delay(800);
        int enableCode = await RunCommandAsync(pnputilPath, $"/enable-device \"{id}\"", isAdmin);
        if (enableCode == 0) return true;

        AppLogger.Info($"pnputil disable/enable returned ({disableCode}, {enableCode}). Trying PowerShell PnP cmdlets...", "BluetoothAdapterHelper");

        // 3. Try PowerShell Disable-PnpDevice / Enable-PnpDevice without restarting bthserv afterwards
        string psScript = BuildPowerShellCycleScript(id);
        int psCode = await RunCommandAsync(powershellPath, $"-NoProfile -Command \"{psScript}\"", isAdmin);
        if (psCode == 0) return true;

        AppLogger.Info($"PowerShell Disable/Enable-PnpDevice returned exit code {psCode}. Trying Enable-PnpDevice and Restart-Service bthserv...", "BluetoothAdapterHelper");

        // 4. Re-enable the adapter defensively (in case step 2 or a timed-out step 3 left it disabled) before restarting bthserv
        string fallbackScript = BuildPowerShellServiceFallbackScript(id);
        int svcCode = await RunCommandAsync(powershellPath, $"-NoProfile -Command \"{fallbackScript}\"", isAdmin);
        return svcCode == 0;
    }

    private static async Task<int> RunCommandAsync(string fileName, string args, bool isAdmin)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                UseShellExecute = !isAdmin,
                Verb = isAdmin ? "" : "runas",
                CreateNoWindow = isAdmin,
                RedirectStandardOutput = isAdmin,
                RedirectStandardError = isAdmin
            };

            using var proc = Process.Start(psi);
            if (proc == null) return -1;

            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            Task? stdoutTask = isAdmin ? proc.StandardOutput.ReadToEndAsync(timeoutCts.Token) : null;
            Task? stderrTask = isAdmin ? proc.StandardError.ReadToEndAsync(timeoutCts.Token) : null;
            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                if (stdoutTask != null) await stdoutTask.ConfigureAwait(false);
                if (stderrTask != null) await stderrTask.ConfigureAwait(false);
                return proc.ExitCode;
            }
            catch (OperationCanceledException)
            {
                AppLogger.Warn($"RunCommandAsync timed out for '{fileName} {args}'", "BluetoothAdapterHelper");
                try { proc.Kill(entireProcessTree: true); } catch { }
                return -1;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Debug($"RunCommandAsync failed for '{fileName} {args}': {ex.Message}", "BluetoothAdapterHelper");
            return -1;
        }
    }
}
