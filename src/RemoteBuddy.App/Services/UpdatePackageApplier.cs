// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace RemoteBuddy.App.Services;

/// <summary>
/// File-level operations for replacing the single-file Remote Buddy executable.
/// Kept separate from orchestration so backup/rollback/extraction can be unit tested.
/// </summary>
internal static class UpdatePackageApplier
{
    internal const string ExeFileName = "RemoteBuddy.App.exe";
    internal const string BackupSuffix = ".bak";
    internal const string NewSuffix = ".new";

    internal static bool IsDirectoryWritable(string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            string probe = Path.Combine(directory, $".remote-buddy-write-{Guid.NewGuid():N}");
            File.WriteAllBytes(probe, [1]);
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException)
        {
            return false;
        }
    }

    internal static void VerifyPackageSha256(string zipPath, string expectedSha256)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var stream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: false);
        byte[] buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            hash.AppendData(buffer, 0, read);
        }
        string actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Update package SHA-256 mismatch.");
    }

    internal static void ExtractExecutable(string zipPath, string destinationPath)
    {
        if (!TryExtractFile(zipPath, ExeFileName, destinationPath))
            throw new InvalidDataException($"The update package does not contain {ExeFileName}.");
    }

    /// <summary>
    /// Extracts a root-level file from the release ZIP when present. Returns false for
    /// packages that predate the file (e.g. older packages without the Gadget DLL).
    /// </summary>
    internal static bool TryExtractFile(string zipPath, string entryName, string destinationPath)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var entry = archive.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/'), entryName, StringComparison.OrdinalIgnoreCase));
        if (entry is null || entry.Length <= 0)
            return false;

        string? directory = Path.GetDirectoryName(destinationPath);
        if (directory is not null) Directory.CreateDirectory(directory);
        if (File.Exists(destinationPath)) File.Delete(destinationPath);
        entry.ExtractToFile(destinationPath);
        return true;
    }

    internal static string ReplaceExecutable(string installDirectory, string newExePath, string exeFileName = ExeFileName) =>
        ReplaceFile(installDirectory, exeFileName, newExePath)
        ?? throw new FileNotFoundException("The installed executable was not found.", Path.Combine(installDirectory, exeFileName));

    /// <summary>
    /// Replaces one installed file with backup/rollback support. Returns the backup path,
    /// or null when the file did not previously exist (e.g. first DLL install).
    /// </summary>
    internal static string? ReplaceFile(string installDirectory, string fileName, string newFilePath)
    {
        string target = Path.Combine(installDirectory, fileName);
        string backup = target + BackupSuffix;
        string stagedNew = target + NewSuffix;
        bool hadExisting = File.Exists(target);

        string fullNew = Path.GetFullPath(newFilePath);
        string fullStaged = Path.GetFullPath(stagedNew);
        bool separateSource = !string.Equals(fullNew, fullStaged, StringComparison.OrdinalIgnoreCase);
        if (separateSource)
            File.Copy(fullNew, fullStaged, overwrite: true);

        try
        {
            if (hadExisting)
            {
                if (File.Exists(backup))
                    RetryFileOperation(() => File.Delete(backup));
                RetryFileOperation(() => File.Move(target, backup));
            }

            try
            {
                RetryFileOperation(() => File.Move(fullStaged, target));
            }
            catch
            {
                try { if (File.Exists(target)) RetryFileOperation(() => File.Delete(target)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                if (hadExisting && File.Exists(backup))
                    RetryFileOperation(() => File.Move(backup, target));
                throw;
            }
        }
        catch
        {
            try { if (separateSource && File.Exists(fullStaged)) File.Delete(fullStaged); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }

        if (separateSource)
        {
            try { if (File.Exists(fullNew)) File.Delete(fullNew); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return hadExisting ? backup : null;
    }

    internal static bool RollbackExecutable(string installDirectory, string backupPath, string exeFileName = ExeFileName) =>
        RollbackFile(installDirectory, exeFileName, backupPath);

    /// <summary>
    /// Restores a previously replaced file from its backup. Returns false and leaves the
    /// current file in place when an expected backup (<paramref name="backupPath"/> non-null)
    /// is missing; deletes the target and returns true for first-time installs (null backup).
    /// </summary>
    internal static bool RollbackFile(string installDirectory, string fileName, string? backupPath)
    {
        string target = Path.Combine(installDirectory, fileName);
        if (backupPath is null)
        {
            if (File.Exists(target))
                RetryFileOperation(() => File.Delete(target));
            return true;
        }

        if (!File.Exists(backupPath))
            return false;

        RetryFileOperation(() => File.Move(backupPath, target, overwrite: true));
        return true;
    }

    internal static void RetryFileOperation(Action operation, int maxAttempts = 10, int delayMs = 200)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                operation();
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(delayMs);
            }
        }
    }

    internal static Process? Launch(string exePath, string workingDirectory, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false
        };
        foreach (string arg in args) psi.ArgumentList.Add(arg);
        return Process.Start(psi);
    }

    internal static bool WaitForProcessExit(int pid, TimeSpan timeout, DateTime? expectedStartTimeUtc = null)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (expectedStartTimeUtc is { } expected)
            {
                try
                {
                    DateTime actual = process.StartTime.ToUniversalTime();
                    if (Math.Abs((actual - expected).TotalSeconds) > 2)
                    {
                        // PID has already been reused by a different process.
                        return true;
                    }
                }
                catch (Win32Exception)
                {
                    // Fall through to WaitForExit if StartTime cannot be queried.
                }
                catch (InvalidOperationException)
                {
                    return true;
                }
            }
            return process.WaitForExit((int)timeout.TotalMilliseconds);
        }
        catch (ArgumentException)
        {
            // Already exited.
            return true;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }
}
