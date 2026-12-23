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
        using var archive = ZipFile.OpenRead(zipPath);
        var entry = archive.Entries.FirstOrDefault(e =>
            string.Equals(e.FullName.Replace('\\', '/'), ExeFileName, StringComparison.OrdinalIgnoreCase));
        if (entry is null || entry.Length <= 0)
            throw new InvalidDataException($"The update package does not contain {ExeFileName}.");

        string? directory = Path.GetDirectoryName(destinationPath);
        if (directory is not null) Directory.CreateDirectory(directory);
        if (File.Exists(destinationPath)) File.Delete(destinationPath);
        entry.ExtractToFile(destinationPath);
    }

    internal static string ReplaceExecutable(string installDirectory, string newExePath, string exeFileName = ExeFileName)
    {
        string target = Path.Combine(installDirectory, exeFileName);
        string backup = target + BackupSuffix;
        string stagedNew = target + NewSuffix;
        if (!File.Exists(target))
            throw new FileNotFoundException("The installed executable was not found.", target);

        string fullNew = Path.GetFullPath(newExePath);
        string fullStaged = Path.GetFullPath(stagedNew);
        bool separateSource = !string.Equals(fullNew, fullStaged, StringComparison.OrdinalIgnoreCase);
        if (separateSource)
            File.Copy(fullNew, fullStaged, overwrite: true);

        try
        {
            if (File.Exists(backup))
                RetryFileOperation(() => File.Delete(backup));

            RetryFileOperation(() => File.Move(target, backup));
            try
            {
                RetryFileOperation(() => File.Move(fullStaged, target));
            }
            catch
            {
                try { if (File.Exists(target)) RetryFileOperation(() => File.Delete(target)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                if (File.Exists(backup))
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
        return backup;
    }

    internal static void RollbackExecutable(string installDirectory, string backupPath, string exeFileName = ExeFileName)
    {
        string target = Path.Combine(installDirectory, exeFileName);
        if (File.Exists(target))
            RetryFileOperation(() => File.Delete(target));
        RetryFileOperation(() => File.Move(backupPath, target));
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
