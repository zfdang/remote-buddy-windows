// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using RemoteBuddy.Core.Diagnostics;
using RemoteBuddy.Platform.Windows.Bluetooth;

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

    private static readonly string TempRoot = Path.Combine(Path.GetTempPath(), "RemoteBuddy-Updates");
    private static readonly string ProfileDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RemoteBuddy");

    private readonly Action _requestExit;
    private readonly Func<bool> _isAdministrator;
    private readonly Func<string?> _processPath;
    private readonly IReadOnlyList<string> _originalLaunchArgs;

    internal static string LastUpdateError { get; private set; } = string.Empty;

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

    internal static void ConsumeUpdateResult()
    {
        string resultPath = Path.Combine(ProfileDirectory, ResultFileName);
        if (!File.Exists(resultPath)) return;
        try
        {
            var result = JsonSerializer.Deserialize<UpdateResult>(File.ReadAllText(resultPath));
            LastUpdateError = result is { Success: false } ? result.Error ?? "Unknown update error." : string.Empty;
            if (!string.IsNullOrEmpty(LastUpdateError))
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

    internal async Task DownloadAndRestartAsync(
        WindowsRelease release, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (!release.CanInstall)
            throw new InvalidDataException("The release does not provide a verifiable download.");

        string exePath = _processPath() ?? throw new InvalidOperationException("Cannot resolve the running executable.");
        string installDirectory = Path.GetDirectoryName(exePath)
            ?? throw new InvalidOperationException("Cannot resolve the installation directory.");
        string tempDirectory = Path.Combine(TempRoot, release.Tag);
        Directory.CreateDirectory(tempDirectory);
        string zipPath = Path.Combine(tempDirectory, $"Remote_Buddy_Windows_{release.Tag}_x64.zip");
        string jobPath = Path.Combine(tempDirectory, JobFileName);

        var downloadProgress = progress is null ? null : new Progress<double>(p => progress.Report(p * 0.95));
        await WindowsRelease.DownloadAndVerifyAsync(release, zipPath, downloadProgress, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var job = new UpdateJob
        {
            Tag = release.Tag,
            ZipPath = zipPath,
            Sha256 = release.Sha256!,
            InstallDirectory = installDirectory,
            ExeFileName = UpdatePackageApplier.ExeFileName,
            LaunchArgs = _originalLaunchArgs.ToArray(),
            OldPid = Environment.ProcessId,
            TempDirectory = tempDirectory
        };
        File.WriteAllText(jobPath, JsonSerializer.Serialize(job));
        progress?.Report(100);

        bool needsElevation = !UpdatePackageApplier.IsDirectoryWritable(installDirectory) && !_isAdministrator();
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = needsElevation,
            WorkingDirectory = installDirectory
        };
        psi.ArgumentList.Add(ApplyUpdateArgumentPrefix + jobPath);
        if (needsElevation) psi.Verb = "runas";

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

    /// <summary>
    /// Runs in a separate --apply-update worker after the main instance has exited.
    /// </summary>
    internal static void ApplyUpdate(string jobPath)
    {
        string logPath = Path.Combine(Path.GetDirectoryName(jobPath) ?? TempRoot, WorkerLogFileName);
        string? tag = null;
        string? tempDirectory = null;
        string? installDirectory = null;
        string? exeFileName = null;
        string[]? launchArgs = null;
        string? backup = null;
        try
        {
            var job = JsonSerializer.Deserialize<UpdateJob>(File.ReadAllText(jobPath))
                ?? throw new InvalidDataException("Empty update job.");
            tag = job.Tag;
            tempDirectory = job.TempDirectory;
            installDirectory = job.InstallDirectory;
            exeFileName = job.ExeFileName;
            launchArgs = job.LaunchArgs;
            Log(logPath, $"Applying update {tag}: oldPid={job.OldPid}, installDir={installDirectory}");

            if (!UpdatePackageApplier.WaitForProcessExit(job.OldPid, TimeSpan.FromSeconds(30)))
                throw new InvalidOperationException("The running Remote Buddy instance did not exit in time.");

            UpdatePackageApplier.VerifyPackageSha256(job.ZipPath, job.Sha256);
            string newExe = Path.Combine(job.TempDirectory, UpdatePackageApplier.ExeFileName + UpdatePackageApplier.NewSuffix);
            UpdatePackageApplier.ExtractExecutable(job.ZipPath, newExe);

            backup = UpdatePackageApplier.ReplaceExecutable(installDirectory, newExe, exeFileName);
            Log(logPath, "Executable replaced; starting updated instance.");

            string updatedExe = Path.Combine(installDirectory, exeFileName);
            using var launched = UpdatePackageApplier.Launch(updatedExe, installDirectory, launchArgs);
            if (launched is null)
                throw new InvalidOperationException("Could not start the updated executable.");

            bool crashed = launched.WaitForExit(3000) && launched.ExitCode != 0;
            if (crashed)
                throw new InvalidOperationException($"Updated executable exited with code 0x{launched.ExitCode:X8}.");

            try { File.Delete(backup); } catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            WriteResult(tag, success: true, error: null);

            Log(logPath, "Update completed successfully.");
            TryDeleteDirectory(tempDirectory);
        }
        catch (Exception ex)
        {
            Log(logPath, $"Update failed: {ex}");
            if (backup is not null && installDirectory is not null && exeFileName is not null && File.Exists(backup))
            {
                try
                {
                    UpdatePackageApplier.RollbackExecutable(installDirectory, backup, exeFileName);
                    UpdatePackageApplier.Launch(Path.Combine(installDirectory, exeFileName), installDirectory, launchArgs ?? []);
                    Log(logPath, "Rolled back to the previous executable.");
                }
                catch (Exception rollbackError) { Log(logPath, $"Rollback failed: {rollbackError}"); }
            }
            WriteResult(tag, success: false, error: ex.Message);
            if (tempDirectory is not null) TryDeleteDirectory(tempDirectory, keepWorkerLog: true);
        }
    }

    private static void WriteResult(string? tag, bool success, string? error)
    {
        try
        {
            Directory.CreateDirectory(ProfileDirectory);
            File.WriteAllText(Path.Combine(ProfileDirectory, ResultFileName),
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
        try
        {
            if (keepWorkerLog)
            {
                foreach (string file in Directory.EnumerateFiles(path))
                {
                    if (!string.Equals(Path.GetFileName(file), WorkerLogFileName, StringComparison.OrdinalIgnoreCase))
                        File.Delete(file);
                }
                return;
            }
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Temporary files are harmless; never fail the update on cleanup.
        }
    }

    private sealed class UpdateJob
    {
        public string Tag { get; set; } = string.Empty;
        public string ZipPath { get; set; } = string.Empty;
        public string Sha256 { get; set; } = string.Empty;
        public string InstallDirectory { get; set; } = string.Empty;
        public string ExeFileName { get; set; } = UpdatePackageApplier.ExeFileName;
        public string[] LaunchArgs { get; set; } = [];
        public int OldPid { get; set; }
        public string TempDirectory { get; set; } = string.Empty;
    }

    private sealed class UpdateResult
    {
        public bool Success { get; set; }
        public string? Tag { get; set; }
        public string? Error { get; set; }
    }
}
