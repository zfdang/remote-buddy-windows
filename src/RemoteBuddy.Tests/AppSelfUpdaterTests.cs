// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using RemoteBuddy.App.Services;
using Xunit;

namespace RemoteBuddy.Tests;

public class AppSelfUpdaterTests
{
    [Fact]
    public void VerifyPackageSha256AcceptsMatchingHashAndRejectsMismatch()
    {
        string directory = CreateTempDirectory();
        try
        {
            string package = Path.Combine(directory, "package.zip");
            byte[] content = Encoding.UTF8.GetBytes("single-file-release-payload");
            File.WriteAllBytes(package, content);
            string sha = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

            UpdatePackageApplier.VerifyPackageSha256(package, sha);
            Assert.Throws<InvalidDataException>(() => UpdatePackageApplier.VerifyPackageSha256(package, new string('0', 64)));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void ExtractExecutableTakesOnlyTheSingleExeEntry()
    {
        string directory = CreateTempDirectory();
        try
        {
            string package = Path.Combine(directory, "package.zip");
            CreateZip(package, ("RemoteBuddy.App.exe", "new-exe"), ("LICENSE", "license-text"));
            string destination = Path.Combine(directory, "out", UpdatePackageApplier.ExeFileName + UpdatePackageApplier.NewSuffix);

            UpdatePackageApplier.ExtractExecutable(package, destination);

            Assert.Equal("new-exe", File.ReadAllText(destination));
            Assert.False(File.Exists(Path.Combine(directory, "out", "LICENSE")));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void ExtractExecutableRejectsPackageWithoutExe()
    {
        string directory = CreateTempDirectory();
        try
        {
            string package = Path.Combine(directory, "package.zip");
            CreateZip(package, ("LICENSE", "license-text"));
            Assert.Throws<InvalidDataException>(() => UpdatePackageApplier.ExtractExecutable(
                package, Path.Combine(directory, "RemoteBuddy.App.exe.new")));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void ReplaceExecutableCreatesBackupAndRollsBackCleanly()
    {
        string directory = CreateTempDirectory();
        try
        {
            string installDir = Path.Combine(directory, "install");
            Directory.CreateDirectory(installDir);
            string exe = Path.Combine(installDir, UpdatePackageApplier.ExeFileName);
            string newExe = Path.Combine(directory, UpdatePackageApplier.ExeFileName + UpdatePackageApplier.NewSuffix);
            File.WriteAllText(exe, "old-exe");
            File.WriteAllText(newExe, "new-exe");

            string backup = UpdatePackageApplier.ReplaceExecutable(installDir, newExe);

            Assert.Equal(exe + UpdatePackageApplier.BackupSuffix, backup);
            Assert.Equal("new-exe", File.ReadAllText(exe));
            Assert.Equal("old-exe", File.ReadAllText(backup));
            Assert.False(File.Exists(newExe));

            UpdatePackageApplier.RollbackExecutable(installDir, backup);

            Assert.Equal("old-exe", File.ReadAllText(exe));
            Assert.False(File.Exists(backup));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void WritableDirectoryProbeSucceeds()
    {
        string directory = CreateTempDirectory();
        try
        {
            Assert.True(UpdatePackageApplier.IsDirectoryWritable(directory));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "remote-buddy-update-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CreateZip(string path, params (string Name, string Content)[] entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            var entry = archive.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write(content);
        }
    }
}
