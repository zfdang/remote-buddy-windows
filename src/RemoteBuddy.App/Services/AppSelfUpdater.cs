// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Platform.Windows.Bluetooth;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.Services;

/// <summary>
/// In-app single-file self-update. Downloads a verified release ZIP, then hands off
/// to a short-lived --apply-update worker of the same executable to replace only
/// RemoteBuddy.App.exe after the running instance has exited.
/// </summary>
internal sealed class AppSelfUpdater
{
    internal const string ApplyUpdateArgumentPrefix = "--apply-update=";
    internal const string JobFileName = "update-job.json";
    internal const string ResultFileName = "update-result.json";
    internal const string WorkerLogFileName = "worker.log";
    internal const string UpdaterExeFileName = "RemoteBuddy.Updater.exe";
    internal const string ActiveUpdateMarkerFileName = ".remote-buddy-updating";

    private static readonly TimeSpan WorkerLogRetention = TimeSpan.FromHours(24);
    private static readonly TimeSpan StaleBackupAge = TimeSpan.FromMinutes(5);
    private static readonly string TempRoot = Path.Combine(Path.GetTempPath(), "RemoteBuddy-Updates");
    private static readonly string ProfileDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RemoteBuddy");

    private readonly Action _requestExit;
    private readonly Func<bool> _isAdministrator;
    private readonly Func<string?> _processPath;
    private readonly IReadOnlyList<string> _originalLaunchArgs;

    private static bool _hasPendingUpdateFailure;
    internal static string LastUpdateError { get; private set; } = string.Empty;

    internal static bool TakeLastUpdateFailure()
    {
        bool hadFailure = _hasPendingUpdateFailure;
        _hasPendingUpdateFailure = false;
        return hadFailure;
    }

    internal AppSelfUpdater(
        Action requestExit,
        Func<bool>? isAdministrator = null,
        Func<string?>? processPath = null,
        IReadOnlyList<string>? launchArgs = null)
    {
        _requestExit = requestExit;
        _isAdministrator = isAdministrator ?? BluetoothAdapterHelper.IsAdministrator;
        _processPath = processPath ?? (() => Environment.ProcessPath);
        _originalLaunchArgs = launchArgs ?? [];
    }

    internal static void ConsumeUpdateResult(
        string? profileDirectory = null,
        string? tempRoot = null,
        string? currentExePath = null)
    {
        string profileDir = profileDirectory ?? ProfileDirectory;
        string resultPath = Path.Combine(profileDir, ResultFileName);
        bool hadUpdateResult = File.Exists(resultPath);
        if (hadUpdateResult)
        {
            try
            {
                var result = JsonSerializer.Deserialize<UpdateResult>(File.ReadAllText(resultPath));
                _hasPendingUpdateFailure = result is { Success: false };
                LastUpdateError = _hasPendingUpdateFailure ? result?.Error ?? "Unknown update error." : string.Empty;
                if (_hasPendingUpdateFailure)
                    AppLogger.Warn($"In-app update failed: {LastUpdateError}", "AppSelfUpdater");
                else
                    AppLogger.Info($"In-app update to {result?.Tag} completed.", "AppSelfUpdater");
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                AppLogger.Warn($"Could not read update result: {ex.Message}", "AppSelfUpdater");
            }
            finally
            {
                try { File.Delete(resultPath); } catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        CleanupStaleArtifacts(currentExePath ?? Environment.ProcessPath, tempRoot ?? TempRoot, hadUpdateResult);
    }

    private static void CleanupStaleArtifacts(string? currentExePath, string tempRoot, bool hadUpdateResult)
    {
        if (!string.IsNullOrWhiteSpace(currentExePath))
        {
            string? installDir = Path.GetDirectoryName(currentExePath);
            if (!string.IsNullOrWhiteSpace(installDir))
            {
                DateTime nowUtc = DateTime.UtcNow;
                string markerPath = Path.Combine(installDir, ActiveUpdateMarkerFileName);
                bool updateInProgress = false;
                try
                {
                    if (File.Exists(markerPath))
                    {
                        if (nowUtc - File.GetLastWriteTimeUtc(markerPath) < StaleBackupAge)
                        {
                            updateInProgress = true;
                        }
                        else
                        {
                            File.Delete(markerPath);
                        }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }

                if (!updateInProgress)
                {
                    foreach (string fileName in new[] { UpdatePackageApplier.ExeFileName, FridaGadgetAssets.DllFileName })
                    {
                        string staleBackup = Path.Combine(installDir, fileName + UpdatePackageApplier.BackupSuffix);
                        try
                        {
                            if (!File.Exists(staleBackup)) continue;
                            if (!hadUpdateResult && nowUtc - File.GetLastWriteTimeUtc(staleBackup) < StaleBackupAge)
                                continue;
                            File.Delete(staleBackup);
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                }
            }
        }

        if (!Directory.Exists(tempRoot)) return;
        try
        {
            DateTime cutoffUtc = DateTime.UtcNow - WorkerLogRetention;
            foreach (string dir in Directory.EnumerateDirectories(tempRoot))
            {
                try
                {
                    string workerLog = Path.Combine(dir, WorkerLogFileName);
                    if (File.Exists(workerLog) && File.GetLastWriteTimeUtc(workerLog) >= cutoffUtc)
                        continue;
                    TryDeleteDirectory(dir);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static bool IsSingleFileHost(string exePath) =>
        !File.Exists(Path.ChangeExtension(exePath, ".dll")) &&
        !File.Exists(Path.ChangeExtension(exePath, ".deps.json"));

    internal static ProcessStartInfo BuildWorkerStartInfo(
        string workerExe, string workerWorkingDir, string jobPath, bool needsElevation)
    {
        var psi = new ProcessStartInfo
        {
            FileName = workerExe,
            UseShellExecute = needsElevation,
            WorkingDirectory = workerWorkingDir
        };
        string arg = ApplyUpdateArgumentPrefix + jobPath;
        if (needsElevation)
        {
            // ProcessStartInfo.ArgumentList is ignored when UseShellExecute is true.
            psi.Verb = "runas";
            psi.Arguments = QuoteWindowsArgument(arg);
        }
        else
        {
            psi.ArgumentList.Add(arg);
        }
        return psi;
    }

    private static string QuoteWindowsArgument(string value)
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

    private static DateTime? GetCurrentProcessStartTimeUtc()
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            return current.StartTime.ToUniversalTime();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    internal async Task DownloadAndRestartAsync(
        WindowsRelease release, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (WindowsRelease.NormalizePackageArch(release.PackageArch) != WindowsRelease.CurrentPackageArch)
            throw new InvalidDataException("Update package architecture does not match the running process.");
        if (!release.CanInstall)
            throw new InvalidDataException("The release does not provide a verifiable download.");

        string exePath = _processPath() ?? throw new InvalidOperationException("Cannot resolve the running executable.");
        if (!IsSingleFileHost(exePath))
            throw new InvalidOperationException("In-app self-update is only supported for single-file releases.");

        string installDirectory = Path.GetDirectoryName(exePath)
            ?? throw new InvalidOperationException("Cannot resolve the installation directory.");
        string tempDirectory = Path.Combine(TempRoot, release.Tag);
        Directory.CreateDirectory(tempDirectory);
        string packageArch = WindowsRelease.NormalizePackageArch(release.PackageArch);
        string zipPath = Path.Combine(tempDirectory, WindowsRelease.GetPackageFileName(release.Tag, packageArch));
        string jobPath = Path.Combine(tempDirectory, JobFileName);

        var downloadProgress = progress is null ? null : new Progress<double>(p => progress.Report(p * 0.95));
        await WindowsRelease.DownloadAndVerifyAsync(release, zipPath, downloadProgress, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var job = new UpdateJob
        {
            Tag = release.Tag,
            PackageArch = packageArch,
            ZipPath = zipPath,
            Sha256 = release.Sha256!,
            Signature = release.Signature,
            InstallDirectory = installDirectory,
            ExeFileName = UpdatePackageApplier.ExeFileName,
            LaunchArgs = _originalLaunchArgs.ToArray(),
            OldPid = Environment.ProcessId,
            OldProcessStartTimeUtc = GetCurrentProcessStartTimeUtc(),
            TempDirectory = tempDirectory,
            ResultPath = Path.Combine(ProfileDirectory, ResultFileName)
        };
        File.WriteAllText(jobPath, JsonSerializer.Serialize(job));
        progress?.Report(100);

        string workerExe = Path.Combine(tempDirectory, UpdaterExeFileName);
        File.Copy(exePath, workerExe, overwrite: true);

        bool needsElevation = !UpdatePackageApplier.IsDirectoryWritable(installDirectory) && !_isAdministrator();
        var psi = BuildWorkerStartInfo(workerExe, tempDirectory, jobPath, needsElevation);

        try
        {
            if (Process.Start(psi) is null)
                throw new InvalidOperationException("Could not start the update worker.");
        }
        catch (Win32Exception ex) when (needsElevation && ex.NativeErrorCode == 1223)
        {
            throw new OperationCanceledException("Administrator elevation was cancelled.", ex);
        }

        AppLogger.Info(
            $"Starting in-app self-update to {release.Tag} (workerElevated={needsElevation}, oldPid={job.OldPid}).",
            "AppSelfUpdater");
        _requestExit();
    }

    internal static void ValidateJob(
        UpdateJob job,
        string jobPath,
        string? tempRootOverride = null)
    {
        if (WindowsRelease.ParseVersion(job.Tag) is null)
            throw new InvalidDataException("Invalid update job tag.");
        string packageArch = WindowsRelease.NormalizePackageArch(job.PackageArch);
        if (packageArch != WindowsRelease.CurrentPackageArch)
        {
            throw new InvalidDataException("Update job package architecture does not match the running process.");
        }
        job.PackageArch = packageArch;
        if (!WindowsRelease.IsSha256Hex(job.Sha256))
            throw new InvalidDataException("Invalid update job SHA-256.");
        if (job.Signature is null ||
            job.Signature.Version != UpdateSignatureVerifier.SupportedVersion ||
            !string.Equals(job.Signature.Algorithm, UpdateSignatureVerifier.SupportedAlgorithm, StringComparison.Ordinal) ||
            !UpdateSignatureVerifier.IsValidKeyId(job.Signature.KeyId) ||
            string.IsNullOrWhiteSpace(job.Signature.Value) ||
            job.Signature.Files is null ||
            UpdateSignatureVerifier.RequiredSignedFiles.Any(f =>
                !job.Signature.Files.TryGetValue(f, out string? h) || !WindowsRelease.IsSha256Hex(h)))
            throw new InvalidDataException("Invalid or missing update job signature.");
        if (!string.Equals(job.ExeFileName, UpdatePackageApplier.ExeFileName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid update job executable name.");

        if (!Path.IsPathFullyQualified(jobPath) ||
            !Path.IsPathFullyQualified(job.InstallDirectory) ||
            !Path.IsPathFullyQualified(job.TempDirectory) ||
            !Path.IsPathFullyQualified(job.ZipPath))
            throw new InvalidDataException("Update job paths must be fully qualified.");

        string allowedTempRoot = EnsureTrailingSeparator(Path.GetFullPath(tempRootOverride ?? TempRoot));
        string fullTempDir = Path.GetFullPath(job.TempDirectory);
        string tempDirWithSep = EnsureTrailingSeparator(fullTempDir);
        if (!tempDirWithSep.StartsWith(allowedTempRoot, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(tempDirWithSep, allowedTempRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Update job temp directory must reside inside the updater temp root.");

        string expectedJobPath = Path.Combine(fullTempDir, JobFileName);
        if (!string.Equals(Path.GetFullPath(jobPath), expectedJobPath, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Update job file must reside inside the job temp directory.");

        string fullZipPath = Path.GetFullPath(job.ZipPath);
        string expectedZipName = WindowsRelease.GetPackageFileName(job.Tag, packageArch);
        if (!fullZipPath.StartsWith(tempDirWithSep, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(fullZipPath), expectedZipName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Update job package path must match the release tag inside the job temp directory.");

        if (!string.IsNullOrEmpty(job.ResultPath))
        {
            if (!Path.IsPathFullyQualified(job.ResultPath))
                throw new InvalidDataException("Invalid update job result path.");
            string fullResultPath = Path.GetFullPath(job.ResultPath);
            string? parentDirName = Path.GetFileName(Path.GetDirectoryName(fullResultPath));
            if (!string.Equals(Path.GetFileName(fullResultPath), ResultFileName, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(parentDirName, "RemoteBuddy", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid update job result path.");
        }

        job.LaunchArgs = (job.LaunchArgs ?? [])
            .Where(a => !string.IsNullOrEmpty(a) && !a.StartsWith(ApplyUpdateArgumentPrefix, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;

    /// <summary>
    /// Runs in a separate --apply-update worker after the main instance has exited.
    /// </summary>
    internal static void ApplyUpdate(
        string jobPath,
        Func<string, string, IReadOnlyList<string>, Process?>? launchReplacement = null,
        IReadOnlyDictionary<string, string>? trustedPublicKeys = null)
    {
        Func<string, string, IReadOnlyList<string>, Process?> launch =
            launchReplacement ?? UpdatePackageApplier.Launch;

        string logPath = Path.Combine(Path.GetDirectoryName(jobPath) ?? TempRoot, WorkerLogFileName);
        string resultPath = Path.Combine(ProfileDirectory, ResultFileName);
        string? tag = null;
        string? tempDirectory = null;
        string? installDirectory = null;
        string? exeFileName = null;
        string[]? launchArgs = null;
        string? backup = null;
        string? dllBackup = null;
        string? markerPath = null;
        bool markerWritten = false;
        bool dllReplaced = false;
        bool oldProcessExited = false;
        bool validatedTempDirectory = false;
        try
        {
            var job = JsonSerializer.Deserialize<UpdateJob>(File.ReadAllText(jobPath))
                ?? throw new InvalidDataException("Empty update job.");
            ValidateJob(job, jobPath);
            validatedTempDirectory = true;
            tag = job.Tag;
            tempDirectory = Path.GetFullPath(job.TempDirectory);
            installDirectory = Path.GetFullPath(job.InstallDirectory);
            exeFileName = job.ExeFileName;
            launchArgs = job.LaunchArgs;
            if (!string.IsNullOrEmpty(job.ResultPath))
                resultPath = Path.GetFullPath(job.ResultPath);
            Log(logPath, $"Applying update {tag}: oldPid={job.OldPid}, installDir={installDirectory}");

            if (!UpdatePackageApplier.WaitForProcessExit(job.OldPid, TimeSpan.FromSeconds(30), job.OldProcessStartTimeUtc))
                throw new InvalidOperationException("The running Remote Buddy instance did not exit in time.");
            oldProcessExited = true;

            long zipSize = new FileInfo(job.ZipPath).Length;
            if (!UpdateSignatureVerifier.VerifySignatureMetadata(
                    job.Tag,
                    WindowsRelease.GetPackageFileName(job.Tag, job.PackageArch),
                    zipSize,
                    job.Sha256,
                    job.Signature,
                    trustedPublicKeys))
            {
                throw new InvalidDataException("Update package ECDSA signature verification failed.");
            }

            UpdatePackageApplier.VerifyPackageSha256(job.ZipPath, job.Sha256);
            // Stage under the real executable name so IsRemoteBuddyExecutableIdentity's
            // file-name check validates what will actually be installed.
            string newExe = Path.Combine(tempDirectory, UpdatePackageApplier.ExeFileName);
            UpdatePackageApplier.ExtractExecutable(job.ZipPath, newExe);
            string newDll = Path.Combine(tempDirectory, FridaGadgetAssets.DllFileName);
            bool hasDll = UpdatePackageApplier.TryExtractFile(job.ZipPath, FridaGadgetAssets.DllFileName, newDll);
            if (!hasDll)
                throw new InvalidDataException($"The update package does not contain {FridaGadgetAssets.DllFileName}.");

            // Re-verify the extracted EXE and DLL against the ECDSA-signed file hashes
            // so any tampering before elevated replacement is rejected.
            UpdateSignatureVerifier.VerifyExtractedBinarySha256(
                newExe, job.Signature!.Files[UpdatePackageApplier.ExeFileName], UpdatePackageApplier.ExeFileName);
            UpdateSignatureVerifier.VerifyExtractedBinarySha256(
                newDll, job.Signature.Files[FridaGadgetAssets.DllFileName], FridaGadgetAssets.DllFileName);

            string targetExe = Path.Combine(installDirectory, exeFileName);
            if (!File.Exists(targetExe) ||
                !SingleInstanceIpc.IsRemoteBuddyExecutableIdentity(targetExe, FileVersionInfo.GetVersionInfo(targetExe)))
                throw new InvalidDataException("Target executable identity did not match Remote Buddy.");
            if (!SingleInstanceIpc.IsRemoteBuddyExecutableIdentity(newExe, FileVersionInfo.GetVersionInfo(newExe)))
                throw new InvalidDataException("Extracted executable identity did not match Remote Buddy.");

            // Mark the transaction in progress before mutating installed files so the
            // candidate instance never deletes active rollback backups during startup.
            markerPath = Path.Combine(installDirectory, ActiveUpdateMarkerFileName);
            File.WriteAllText(markerPath, Environment.ProcessId.ToString());
            markerWritten = true;

            if (hasDll)
            {
                dllBackup = UpdatePackageApplier.ReplaceFile(installDirectory, FridaGadgetAssets.DllFileName, newDll);
                dllReplaced = true;
                Log(logPath, $"Gadget DLL replaced; backup={dllBackup ?? "none"}.");
            }

            backup = UpdatePackageApplier.ReplaceExecutable(installDirectory, newExe, exeFileName);
            Log(logPath, "Executable replaced; starting updated instance.");

            string updatedExe = Path.Combine(installDirectory, exeFileName);
            using var launched = launch(updatedExe, installDirectory, launchArgs);
            if (launched is null)
                throw new InvalidOperationException("Could not start the updated executable.");

            bool crashed = launched.WaitForExit(3000) && launched.ExitCode != 0;
            if (crashed)
                throw new InvalidOperationException($"Updated executable exited with code 0x{launched.ExitCode:X8}.");

            foreach (string? staleBackup in new[] { backup, dllBackup })
            {
                if (staleBackup is null) continue;
                try { UpdatePackageApplier.RetryFileOperation(() => File.Delete(staleBackup)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            TryDeleteFile(markerPath);
            markerWritten = false;
            WriteResult(resultPath, tag, success: true, error: null);

            Log(logPath, "Update completed successfully.");
            TryDeleteDirectory(tempDirectory);
        }
        catch (Exception ex)
        {
            Log(logPath, $"Update failed: {ex}");
            if (backup is not null && installDirectory is not null && exeFileName is not null)
            {
                try
                {
                    bool exeRolledBack = UpdatePackageApplier.RollbackExecutable(installDirectory, backup, exeFileName);
                    Log(logPath, exeRolledBack
                        ? "Rolled back to the previous executable."
                        : "Rollback skipped for executable because backup was missing; preserved current file.");
                }
                catch (Exception rollbackError) { Log(logPath, $"Rollback failed: {rollbackError}"); }
            }
            if (dllReplaced && installDirectory is not null)
            {
                try
                {
                    bool dllRolledBack = UpdatePackageApplier.RollbackFile(installDirectory, FridaGadgetAssets.DllFileName, dllBackup);
                    Log(logPath, dllRolledBack
                        ? $"Rolled back Gadget DLL (backup={dllBackup ?? "none"})."
                        : $"Gadget DLL rollback skipped because backup was missing (backup={dllBackup}); preserved current file.");
                }
                catch (Exception rollbackError) { Log(logPath, $"Gadget DLL rollback failed: {rollbackError}"); }
            }

            WriteResult(resultPath, tag, success: false, error: ex.Message);

            if ((backup is not null || oldProcessExited) && installDirectory is not null && exeFileName is not null)
            {
                string existingExe = Path.Combine(installDirectory, exeFileName);
                if (File.Exists(existingExe))
                {
                    try
                    {
                        launch(existingExe, installDirectory, launchArgs ?? []);
                        Log(logPath, "Relaunched previous executable after update failure.");
                    }
                    catch (Exception relaunchError) { Log(logPath, $"Relaunch failed: {relaunchError}"); }
                }
            }

            if (validatedTempDirectory && tempDirectory is not null)
                TryDeleteDirectory(tempDirectory, keepWorkerLog: true);
        }
        finally
        {
            if (markerWritten && markerPath is not null)
                TryDeleteFile(markerPath);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void WriteResult(string resultPath, string? tag, bool success, string? error)
    {
        try
        {
            string? dir = Path.GetDirectoryName(resultPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(resultPath,
                JsonSerializer.Serialize(new UpdateResult { Success = success, Tag = tag, Error = error }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warn($"Could not write update result: {ex.Message}", "AppSelfUpdater");
        }
    }

    private static void Log(string path, string message)
    {
        try { File.AppendAllText(path, $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}"); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryDeleteDirectory(string path, bool keepWorkerLog = false)
    {
        if (!Directory.Exists(path)) return;
        try
        {
            foreach (string file in Directory.EnumerateFiles(path))
            {
                if (keepWorkerLog && string.Equals(Path.GetFileName(file), WorkerLogFileName, StringComparison.OrdinalIgnoreCase))
                    continue;
                try { File.Delete(file); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            if (!keepWorkerLog)
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Temporary files are harmless (e.g., running updater copy); never fail the update on cleanup.
        }
    }

    internal sealed class UpdateJob
    {
        public string Tag { get; set; } = string.Empty;
        public string PackageArch { get; set; } = "x64";
        public string ZipPath { get; set; } = string.Empty;
        public string Sha256 { get; set; } = string.Empty;
        public WindowsUpdateSignature? Signature { get; set; }
        public string InstallDirectory { get; set; } = string.Empty;
        public string ExeFileName { get; set; } = UpdatePackageApplier.ExeFileName;
        public string[] LaunchArgs { get; set; } = [];
        public int OldPid { get; set; }
        public DateTime? OldProcessStartTimeUtc { get; set; }
        public string TempDirectory { get; set; } = string.Empty;
        public string ResultPath { get; set; } = string.Empty;
    }

    private sealed class UpdateResult
    {
        public bool Success { get; set; }
        public string? Tag { get; set; }
        public string? Error { get; set; }
    }
}
