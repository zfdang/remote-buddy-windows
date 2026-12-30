// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using RemoteBuddy.App.Services;
using RemoteBuddy.Platform.Windows.Input;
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

            Assert.True(UpdatePackageApplier.RollbackExecutable(installDir, backup));

            Assert.Equal("old-exe", File.ReadAllText(exe));
            Assert.False(File.Exists(backup));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConsumeUpdateResult_DuringActiveUpdateWindow_PreservesBackupsAndAllowsRollback(bool startupBeforeWorkerVerdict)
    {
        string root = CreateTempDirectory();
        try
        {
            string exe = Path.Combine(root, UpdatePackageApplier.ExeFileName);
            string dll = Path.Combine(root, FridaGadgetAssets.DllFileName);
            File.WriteAllText(exe, "old-exe");
            File.WriteAllText(dll, "old-dll");
            File.WriteAllText(exe + ".stage", "new-exe");
            File.WriteAllText(dll + ".stage", "new-dll");
            string? dllBackup = UpdatePackageApplier.ReplaceFile(root, Path.GetFileName(dll), dll + ".stage");
            string backup = UpdatePackageApplier.ReplaceExecutable(root, exe + ".stage");
            if (startupBeforeWorkerVerdict)
                AppSelfUpdater.ConsumeUpdateResult(root, Path.Combine(root, "worker"), exe);

            Assert.True(UpdatePackageApplier.RollbackExecutable(root, backup));
            Assert.True(UpdatePackageApplier.RollbackFile(root, Path.GetFileName(dll), dllBackup));
            Assert.Equal("old-exe", File.ReadAllText(exe));
            Assert.Equal("old-dll", File.ReadAllText(dll));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void RollbackFile_DistinguishesMissingExpectedBackupFromFirstInstall()
    {
        string root = CreateTempDirectory();
        try
        {
            string dll = Path.Combine(root, FridaGadgetAssets.DllFileName);
            string missingBackup = dll + UpdatePackageApplier.BackupSuffix;
            File.WriteAllText(dll, "new-dll");

            // Expected backup missing: keep the current file instead of deleting it.
            Assert.False(UpdatePackageApplier.RollbackFile(root, FridaGadgetAssets.DllFileName, missingBackup));
            Assert.True(File.Exists(dll));
            Assert.Equal("new-dll", File.ReadAllText(dll));

            // Null backup means first-time install: remove the newly installed file.
            Assert.True(UpdatePackageApplier.RollbackFile(root, FridaGadgetAssets.DllFileName, backupPath: null));
            Assert.False(File.Exists(dll));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ConsumeUpdateResult_RespectsActiveUpdateMarkerEvenWithResultFile()
    {
        string root = CreateTempDirectory();
        string profileDir = Path.Combine(root, "profile");
        string tempRoot = Path.Combine(root, "updates");
        string installDir = Path.Combine(root, "install");
        Directory.CreateDirectory(profileDir);
        Directory.CreateDirectory(tempRoot);
        Directory.CreateDirectory(installDir);

        string exe = Path.Combine(installDir, UpdatePackageApplier.ExeFileName);
        string exeBackup = exe + UpdatePackageApplier.BackupSuffix;
        string dllBackup = Path.Combine(installDir, FridaGadgetAssets.DllFileName + UpdatePackageApplier.BackupSuffix);
        string markerPath = Path.Combine(installDir, AppSelfUpdater.ActiveUpdateMarkerFileName);
        string resultPath = Path.Combine(profileDir, AppSelfUpdater.ResultFileName);

        File.WriteAllText(exeBackup, "old-exe");
        File.WriteAllText(dllBackup, "old-dll");
        File.WriteAllText(markerPath, "1234");
        File.WriteAllText(resultPath, """{"Success":true,"Tag":"v26-12-23.396"}""");

        try
        {
            AppSelfUpdater.ConsumeUpdateResult(profileDir, tempRoot, exe);
            Assert.True(File.Exists(exeBackup));
            Assert.True(File.Exists(dllBackup));
            Assert.True(File.Exists(markerPath));

            // Stale backups without an active marker are cleaned up.
            File.Delete(markerPath);
            DateTime staleTime = DateTime.UtcNow - TimeSpan.FromMinutes(10);
            File.SetLastWriteTimeUtc(exeBackup, staleTime);
            File.SetLastWriteTimeUtc(dllBackup, staleTime);

            AppSelfUpdater.ConsumeUpdateResult(profileDir, tempRoot, exe);
            Assert.False(File.Exists(exeBackup));
            Assert.False(File.Exists(dllBackup));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void ApplyUpdate_RollsBackExeAndDllWhenCandidateExitsNonZeroAfterStartupCleanup()
    {
        if (!OperatingSystem.IsWindows()) return;

        string updaterTempRoot = Path.Combine(Path.GetTempPath(), "RemoteBuddy-Updates");
        string tag = "v26-12-23." + Random.Shared.Next(500, 999);
        string jobDir = Path.Combine(updaterTempRoot, $"test-{Guid.NewGuid():N}");
        string profileDir = CreateTempDirectory();
        string installDir = Path.Combine(profileDir, "install");
        Directory.CreateDirectory(jobDir);
        Directory.CreateDirectory(installDir);

        byte[] validIdentityExe = File.ReadAllBytes(typeof(AppSelfUpdater).Assembly.Location);
        byte[] oldExeBytes = [.. validIdentityExe, .. Encoding.UTF8.GetBytes("old-build")];
        string targetExe = Path.Combine(installDir, UpdatePackageApplier.ExeFileName);
        File.WriteAllBytes(targetExe, oldExeBytes);
        string targetDll = Path.Combine(installDir, FridaGadgetAssets.DllFileName);
        File.WriteAllText(targetDll, "old-gadget-dll");
        byte[] newDllBytes = Encoding.UTF8.GetBytes("new-gadget-dll");

        string zipPath = Path.Combine(jobDir, WindowsRelease.GetPackageFileName(tag, WindowsRelease.CurrentPackageArch));
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var exeEntry = archive.CreateEntry(UpdatePackageApplier.ExeFileName, CompressionLevel.NoCompression);
            using (var stream = exeEntry.Open()) stream.Write(validIdentityExe);
            var dllEntry = archive.CreateEntry(FridaGadgetAssets.RelativeDllPath, CompressionLevel.NoCompression);
            using (var stream = dllEntry.Open()) stream.Write(newDllBytes);
        }
        var (sha, signature, publicKeys) = SignTestZip(zipPath, tag);
        string resultDir = Path.Combine(profileDir, "RemoteBuddy");
        Directory.CreateDirectory(resultDir);
        string resultPath = Path.Combine(resultDir, AppSelfUpdater.ResultFileName);
        string jobPath = Path.Combine(jobDir, AppSelfUpdater.JobFileName);
        var job = new AppSelfUpdater.UpdateJob
        {
            Tag = tag,
            PackageArch = WindowsRelease.CurrentPackageArch,
            ZipPath = zipPath,
            Sha256 = sha,
            Signature = signature,
            InstallDirectory = installDir,
            ExeFileName = UpdatePackageApplier.ExeFileName,
            LaunchArgs = [],
            OldPid = int.MaxValue,
            TempDirectory = jobDir,
            ResultPath = resultPath
        };
        File.WriteAllText(jobPath, System.Text.Json.JsonSerializer.Serialize(job));

        int launchCount = 0;
        try
        {
            AppSelfUpdater.ApplyUpdate(jobPath, (exe, _, _) =>
            {
                launchCount++;
                if (launchCount == 1)
                {
                    // Simulate candidate running startup cleanup before exiting non-zero.
                    AppSelfUpdater.ConsumeUpdateResult(resultDir, updaterTempRoot, exe);
                    var crash = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit 1")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    return System.Diagnostics.Process.Start(crash);
                }

                var relaunch = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit 0")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                return System.Diagnostics.Process.Start(relaunch);
            }, trustedPublicKeys: publicKeys);

            Assert.Contains("\"Success\":false", File.ReadAllText(resultPath));
            Assert.Equal(oldExeBytes, File.ReadAllBytes(targetExe));
            Assert.Equal("old-gadget-dll", File.ReadAllText(targetDll));
            Assert.False(File.Exists(Path.Combine(installDir, AppSelfUpdater.ActiveUpdateMarkerFileName)));
            Assert.Equal(2, launchCount);
        }
        finally
        {
            if (Directory.Exists(jobDir)) Directory.Delete(jobDir, recursive: true);
            if (Directory.Exists(profileDir)) Directory.Delete(profileDir, recursive: true);
        }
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

    [Fact]
    public void ValidateJobAcceptsValidJobStripsRecursiveArgAndRejectsTamperedFields()
    {
        string tempRoot = CreateTempDirectory();
        string jobDir = Path.Combine(tempRoot, "v26-12-23.396");
        Directory.CreateDirectory(jobDir);
        string zipPath = Path.Combine(jobDir, WindowsRelease.GetPackageFileName("v26-12-23.396", WindowsRelease.CurrentPackageArch));
        string jobPath = Path.Combine(jobDir, AppSelfUpdater.JobFileName);
        string installDir = Path.Combine(tempRoot, "install");
        string resultDir = Path.Combine(tempRoot, "RemoteBuddy");
        string resultPath = Path.Combine(resultDir, AppSelfUpdater.ResultFileName);
        string validSha = new('a', 64);

        try
        {
            AppSelfUpdater.UpdateJob CreateValidJob() => new()
            {
                Tag = "v26-12-23.396",
                PackageArch = WindowsRelease.CurrentPackageArch,
                ZipPath = zipPath,
                Sha256 = validSha,
                Signature = CreateDummySignature(),
                InstallDirectory = installDir,
                ExeFileName = UpdatePackageApplier.ExeFileName,
                LaunchArgs = ["--minimized", "--apply-update=C:\\evil.json", "--custom"],
                OldPid = 1234,
                TempDirectory = jobDir,
                ResultPath = resultPath
            };

            var valid = CreateValidJob();
            AppSelfUpdater.ValidateJob(valid, jobPath, tempRoot);
            Assert.Equal(["--minimized", "--custom"], valid.LaunchArgs);

            var missingSignature = CreateValidJob();
            missingSignature.Signature = null;
            Assert.Throws<InvalidDataException>(() => AppSelfUpdater.ValidateJob(missingSignature, jobPath, tempRoot));

            var badTag = CreateValidJob();
            badTag.Tag = "not-a-tag";
            Assert.Throws<InvalidDataException>(() => AppSelfUpdater.ValidateJob(badTag, jobPath, tempRoot));

            var badSha = CreateValidJob();
            badSha.Sha256 = "xyz";
            Assert.Throws<InvalidDataException>(() => AppSelfUpdater.ValidateJob(badSha, jobPath, tempRoot));

            var badExe = CreateValidJob();
            badExe.ExeFileName = "cmd.exe";
            Assert.Throws<InvalidDataException>(() => AppSelfUpdater.ValidateJob(badExe, jobPath, tempRoot));

            var traversalExe = CreateValidJob();
            traversalExe.ExeFileName = @"..\RemoteBuddy.App.exe";
            Assert.Throws<InvalidDataException>(() => AppSelfUpdater.ValidateJob(traversalExe, jobPath, tempRoot));

            var outsideTemp = CreateValidJob();
            outsideTemp.TempDirectory = tempRoot + "-evil";
            outsideTemp.ZipPath = Path.Combine(outsideTemp.TempDirectory, WindowsRelease.GetPackageFileName("v26-12-23.396", WindowsRelease.CurrentPackageArch));
            Assert.Throws<InvalidDataException>(() => AppSelfUpdater.ValidateJob(outsideTemp, jobPath, tempRoot));

            var mismatchedJobPath = CreateValidJob();
            Assert.Throws<InvalidDataException>(() => AppSelfUpdater.ValidateJob(
                mismatchedJobPath, Path.Combine(tempRoot, AppSelfUpdater.JobFileName), tempRoot));

            var wrongZipName = CreateValidJob();
            wrongZipName.ZipPath = Path.Combine(jobDir, "other.zip");
            Assert.Throws<InvalidDataException>(() => AppSelfUpdater.ValidateJob(wrongZipName, jobPath, tempRoot));

            var outsideZip = CreateValidJob();
            outsideZip.ZipPath = Path.Combine(tempRoot, WindowsRelease.GetPackageFileName("v26-12-23.396", WindowsRelease.CurrentPackageArch));
            Assert.Throws<InvalidDataException>(() => AppSelfUpdater.ValidateJob(outsideZip, jobPath, tempRoot));

            var badResultName = CreateValidJob();
            badResultName.ResultPath = Path.Combine(resultDir, "not-result.json");
            Assert.Throws<InvalidDataException>(() => AppSelfUpdater.ValidateJob(badResultName, jobPath, tempRoot));

            var badResultParent = CreateValidJob();
            badResultParent.ResultPath = Path.Combine(tempRoot, AppSelfUpdater.ResultFileName);
            Assert.Throws<InvalidDataException>(() => AppSelfUpdater.ValidateJob(badResultParent, jobPath, tempRoot));

            var wrongArch = CreateValidJob();
            wrongArch.PackageArch = WindowsRelease.CurrentPackageArch == "x64" ? "arm64" : "x64";
            wrongArch.ZipPath = Path.Combine(jobDir, WindowsRelease.GetPackageFileName(wrongArch.Tag, wrongArch.PackageArch));
            Assert.Throws<InvalidDataException>(() => AppSelfUpdater.ValidateJob(wrongArch, jobPath, tempRoot));

            var badArch = CreateValidJob();
            badArch.PackageArch = "x86";
            Assert.Throws<InvalidDataException>(() => AppSelfUpdater.ValidateJob(badArch, jobPath, tempRoot));
        }
        finally { Directory.Delete(tempRoot, recursive: true); }
    }

    [Fact]
    public void BuildWorkerStartInfoSetsQuotedArgumentsWhenElevatedAndArgumentListWhenUnelevated()
    {
        const string workerExe = @"C:\Users\Alice Smith\AppData\Local\Temp\RemoteBuddy-Updates\v26-12-23.396\RemoteBuddy.Updater.exe";
        const string workingDir = @"C:\Users\Alice Smith\AppData\Local\Temp\RemoteBuddy-Updates\v26-12-23.396";
        const string jobPath = @"C:\Users\Alice Smith\AppData\Local\Temp\RemoteBuddy-Updates\v26-12-23.396\update-job.json";

        var elevated = AppSelfUpdater.BuildWorkerStartInfo(workerExe, workingDir, jobPath, needsElevation: true);
        Assert.True(elevated.UseShellExecute);
        Assert.Equal("runas", elevated.Verb);
        Assert.Empty(elevated.ArgumentList);
        Assert.Equal($"\"--apply-update={jobPath}\"", elevated.Arguments);

        var unelevated = AppSelfUpdater.BuildWorkerStartInfo(workerExe, workingDir, jobPath, needsElevation: false);
        Assert.False(unelevated.UseShellExecute);
        Assert.True(string.IsNullOrEmpty(unelevated.Verb));
        Assert.True(string.IsNullOrEmpty(unelevated.Arguments));
        Assert.Equal([$"--apply-update={jobPath}"], unelevated.ArgumentList);
    }

    [Fact]
    public void IsSingleFileHostDetectsSingleFileVsFrameworkDependent()
    {
        string directory = CreateTempDirectory();
        try
        {
            string exe = Path.Combine(directory, UpdatePackageApplier.ExeFileName);
            File.WriteAllText(exe, "exe");
            Assert.True(AppSelfUpdater.IsSingleFileHost(exe));

            string dll = Path.ChangeExtension(exe, ".dll");
            File.WriteAllText(dll, "dll");
            Assert.False(AppSelfUpdater.IsSingleFileHost(exe));

            File.Delete(dll);
            string deps = Path.ChangeExtension(exe, ".deps.json");
            File.WriteAllText(deps, "{}");
            Assert.False(AppSelfUpdater.IsSingleFileHost(exe));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void WaitForProcessExitReturnsImmediatelyOnPidReuse()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        bool exited = UpdatePackageApplier.WaitForProcessExit(
            Environment.ProcessId, TimeSpan.FromSeconds(10), DateTime.UtcNow.AddHours(-1));
        sw.Stop();
        Assert.True(exited);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void ConsumeUpdateResultTracksFailureOnceAndCleansStaleArtifacts()
    {
        string directory = CreateTempDirectory();
        string profileDir = Path.Combine(directory, "profile");
        string tempRoot = Path.Combine(directory, "updates");
        string installDir = Path.Combine(directory, "install");
        Directory.CreateDirectory(profileDir);
        Directory.CreateDirectory(tempRoot);
        Directory.CreateDirectory(installDir);

        string oldDir = Path.Combine(tempRoot, "v26-12-01.001");
        Directory.CreateDirectory(oldDir);
        File.WriteAllText(Path.Combine(oldDir, "leftover.bin"), "old");

        string recentFailureDir = Path.Combine(tempRoot, "v26-12-23.396");
        Directory.CreateDirectory(recentFailureDir);
        string recentLog = Path.Combine(recentFailureDir, AppSelfUpdater.WorkerLogFileName);
        File.WriteAllText(recentLog, "recent failure");

        string fakeExe = Path.Combine(installDir, UpdatePackageApplier.ExeFileName);
        string staleBackup = fakeExe + UpdatePackageApplier.BackupSuffix;
        File.WriteAllText(staleBackup, "stale-backup");

        string resultPath = Path.Combine(profileDir, AppSelfUpdater.ResultFileName);
        File.WriteAllText(resultPath, """{"Success":false,"Tag":"v26-12-23.396","Error":"boom"}""");

        try
        {
            AppSelfUpdater.ConsumeUpdateResult(profileDir, tempRoot, fakeExe);

            Assert.False(File.Exists(resultPath));
            Assert.False(File.Exists(staleBackup));
            Assert.False(Directory.Exists(oldDir));
            Assert.True(File.Exists(recentLog));
            Assert.Equal("boom", AppSelfUpdater.LastUpdateError);
            Assert.True(AppSelfUpdater.TakeLastUpdateFailure());
            Assert.False(AppSelfUpdater.TakeLastUpdateFailure());
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void ApplyUpdateFailureWritesResultAndPreservesWorkerLog()
    {
        string updaterTempRoot = Path.Combine(Path.GetTempPath(), "RemoteBuddy-Updates");
        string tag = "v26-12-23." + Random.Shared.Next(500, 999);
        string jobDir = Path.Combine(updaterTempRoot, $"test-{Guid.NewGuid():N}");
        string profileDir = CreateTempDirectory();
        string nonExistentInstallDir = Path.Combine(profileDir, "missing-install");
        Directory.CreateDirectory(jobDir);

        string zipPath = Path.Combine(jobDir, WindowsRelease.GetPackageFileName(tag, WindowsRelease.CurrentPackageArch));
        File.WriteAllText(zipPath, "corrupted-zip-content");
        string jobPath = Path.Combine(jobDir, AppSelfUpdater.JobFileName);
        string resultDir = Path.Combine(profileDir, "RemoteBuddy");
        Directory.CreateDirectory(resultDir);
        string resultPath = Path.Combine(resultDir, AppSelfUpdater.ResultFileName);

        var job = new AppSelfUpdater.UpdateJob
        {
            Tag = tag,
            PackageArch = WindowsRelease.CurrentPackageArch,
            ZipPath = zipPath,
            Sha256 = new string('b', 64),
            Signature = CreateDummySignature(),
            InstallDirectory = nonExistentInstallDir,
            ExeFileName = UpdatePackageApplier.ExeFileName,
            LaunchArgs = [],
            OldPid = int.MaxValue,
            TempDirectory = jobDir,
            ResultPath = resultPath
        };
        File.WriteAllText(jobPath, System.Text.Json.JsonSerializer.Serialize(job));

        try
        {
            AppSelfUpdater.ApplyUpdate(jobPath);

            Assert.True(File.Exists(resultPath));
            string resultJson = File.ReadAllText(resultPath);
            Assert.Contains("\"Success\":false", resultJson);
            Assert.True(File.Exists(Path.Combine(jobDir, AppSelfUpdater.WorkerLogFileName)));
            Assert.False(File.Exists(zipPath));
            Assert.False(File.Exists(jobPath));
        }
        finally
        {
            if (Directory.Exists(jobDir)) Directory.Delete(jobDir, recursive: true);
            if (Directory.Exists(profileDir)) Directory.Delete(profileDir, recursive: true);
        }
    }

    [Fact]
    public void ApplyUpdateSucceedsWithRealExecutableIdentity()
    {
        string updaterTempRoot = Path.Combine(Path.GetTempPath(), "RemoteBuddy-Updates");
        string tag = "v26-12-23." + Random.Shared.Next(500, 999);
        string jobDir = Path.Combine(updaterTempRoot, $"test-{Guid.NewGuid():N}");
        string profileDir = CreateTempDirectory();
        string installDir = Path.Combine(profileDir, "install");
        Directory.CreateDirectory(jobDir);
        Directory.CreateDirectory(installDir);

        // The built RemoteBuddy.App.dll carries the real VERSIONINFO resource and is
        // not a single-file host, so it stands in for both the installed and the
        // extracted executable while exercising the production identity check.
        byte[] validIdentityExe = File.ReadAllBytes(typeof(AppSelfUpdater).Assembly.Location);
        string targetExe = Path.Combine(installDir, UpdatePackageApplier.ExeFileName);
        File.WriteAllBytes(targetExe, [.. validIdentityExe, .. Encoding.UTF8.GetBytes("previous-build")]);

        string zipPath = Path.Combine(jobDir, WindowsRelease.GetPackageFileName(tag, WindowsRelease.CurrentPackageArch));
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry(UpdatePackageApplier.ExeFileName);
            using (var stream = entry.Open()) stream.Write(validIdentityExe);
            var dllEntry = archive.CreateEntry(FridaGadgetAssets.RelativeDllPath);
            using (var stream = dllEntry.Open()) stream.Write(Encoding.UTF8.GetBytes("signed-gadget-dll"));
        }
        var (sha, signature, publicKeys) = SignTestZip(zipPath, tag);
        string resultDir = Path.Combine(profileDir, "RemoteBuddy");
        Directory.CreateDirectory(resultDir);
        string resultPath = Path.Combine(resultDir, AppSelfUpdater.ResultFileName);
        string jobPath = Path.Combine(jobDir, AppSelfUpdater.JobFileName);

        var job = new AppSelfUpdater.UpdateJob
        {
            Tag = tag,
            PackageArch = WindowsRelease.CurrentPackageArch,
            ZipPath = zipPath,
            Sha256 = sha,
            Signature = signature,
            InstallDirectory = installDir,
            ExeFileName = UpdatePackageApplier.ExeFileName,
            LaunchArgs = ["--minimized"],
            OldPid = int.MaxValue,
            TempDirectory = jobDir,
            ResultPath = resultPath
        };
        File.WriteAllText(jobPath, System.Text.Json.JsonSerializer.Serialize(job));

        var launched = new List<(string Exe, string[] Args)>();
        try
        {
            AppSelfUpdater.ApplyUpdate(jobPath, (exe, _, args) =>
            {
                launched.Add((exe, [.. args]));
                var probe = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit 0")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                return System.Diagnostics.Process.Start(probe);
            }, trustedPublicKeys: publicKeys);

            Assert.True(File.Exists(resultPath));
            Assert.Contains("\"Success\":true", File.ReadAllText(resultPath));
            Assert.Equal(validIdentityExe.Length, new FileInfo(targetExe).Length);
            Assert.False(File.Exists(targetExe + UpdatePackageApplier.BackupSuffix));
            Assert.Single(launched);
            Assert.Equal(targetExe, launched[0].Exe);
            Assert.Equal(["--minimized"], launched[0].Args);
            string workerLog = Path.Combine(jobDir, AppSelfUpdater.WorkerLogFileName);
            if (File.Exists(workerLog))
                Assert.Contains("Update completed successfully.", File.ReadAllText(workerLog));
        }
        finally
        {
            if (Directory.Exists(jobDir)) Directory.Delete(jobDir, recursive: true);
            if (Directory.Exists(profileDir)) Directory.Delete(profileDir, recursive: true);
        }
    }

    [Fact]
    public void ApplyUpdateReplacesGadgetDllBesideExecutable()
    {
        // Locate the pinned Frida Gadget DLL produced by the Windows build (needed so
        // FridaGadgetAssets.VerifyDllHash succeeds against the production SHA-256).
        string? gadgetDll = FridaGadgetAssets.FindBundledDllPath(AppContext.BaseDirectory);
        if (gadgetDll == null || !File.Exists(gadgetDll))
        {
            gadgetDll = Path.GetFullPath(Path.Combine(
                AppContext.BaseDirectory, "..", "..", "..", "..",
                "RemoteBuddy.Platform.Windows", "obj", "frida-gadget",
                FridaGadgetAssets.Version, FridaGadgetAssets.DllFileName));
        }
        Assert.True(File.Exists(gadgetDll), $"Built Frida Gadget DLL not found at {gadgetDll}");
        byte[] gadgetBytes = File.ReadAllBytes(gadgetDll);

        string updaterTempRoot = Path.Combine(Path.GetTempPath(), "RemoteBuddy-Updates");
        string tag = "v26-12-23." + Random.Shared.Next(500, 999);
        string jobDir = Path.Combine(updaterTempRoot, $"test-{Guid.NewGuid():N}");
        string profileDir = CreateTempDirectory();
        string installDir = Path.Combine(profileDir, "install");
        Directory.CreateDirectory(jobDir);
        Directory.CreateDirectory(installDir);

        byte[] validIdentityExe = File.ReadAllBytes(typeof(AppSelfUpdater).Assembly.Location);
        string targetExe = Path.Combine(installDir, UpdatePackageApplier.ExeFileName);
        File.WriteAllBytes(targetExe, validIdentityExe);
        string targetDll = Path.Combine(installDir, FridaGadgetAssets.DllFileName);
        File.WriteAllText(targetDll, "old-gadget-dll");

        string zipPath = Path.Combine(jobDir, WindowsRelease.GetPackageFileName(tag, WindowsRelease.CurrentPackageArch));
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var exeEntry = archive.CreateEntry(UpdatePackageApplier.ExeFileName, CompressionLevel.NoCompression);
            using (var stream = exeEntry.Open()) stream.Write(validIdentityExe);
            var dllEntry = archive.CreateEntry(FridaGadgetAssets.RelativeDllPath, CompressionLevel.NoCompression);
            using (var stream = dllEntry.Open()) stream.Write(gadgetBytes);
        }
        var (sha, signature, publicKeys) = SignTestZip(zipPath, tag);
        string resultDir = Path.Combine(profileDir, "RemoteBuddy");
        Directory.CreateDirectory(resultDir);
        string resultPath = Path.Combine(resultDir, AppSelfUpdater.ResultFileName);
        string jobPath = Path.Combine(jobDir, AppSelfUpdater.JobFileName);
        var job = new AppSelfUpdater.UpdateJob
        {
            Tag = tag,
            PackageArch = WindowsRelease.CurrentPackageArch,
            ZipPath = zipPath,
            Sha256 = sha,
            Signature = signature,
            InstallDirectory = installDir,
            ExeFileName = UpdatePackageApplier.ExeFileName,
            LaunchArgs = [],
            OldPid = int.MaxValue,
            TempDirectory = jobDir,
            ResultPath = resultPath
        };
        File.WriteAllText(jobPath, System.Text.Json.JsonSerializer.Serialize(job));

        try
        {
            AppSelfUpdater.ApplyUpdate(jobPath, (exe, _, _) =>
            {
                var probe = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit 0")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                return System.Diagnostics.Process.Start(probe);
            }, trustedPublicKeys: publicKeys);

            Assert.Contains("\"Success\":true", File.ReadAllText(resultPath));
            Assert.True(FridaGadgetAssets.VerifyDllHash(targetDll, out _));
            Assert.Equal(gadgetBytes.Length, new FileInfo(targetDll).Length);
            Assert.False(File.Exists(targetDll + UpdatePackageApplier.BackupSuffix));
            Assert.False(File.Exists(targetExe + UpdatePackageApplier.BackupSuffix));
        }
        finally
        {
            if (Directory.Exists(jobDir)) Directory.Delete(jobDir, recursive: true);
            if (Directory.Exists(profileDir)) Directory.Delete(profileDir, recursive: true);
        }
    }

    [Fact]
    public void ApplyUpdateAllowsUpgradedGadgetDllWithDifferentHash()
    {
        string updaterTempRoot = Path.Combine(Path.GetTempPath(), "RemoteBuddy-Updates");
        string tag = "v26-12-23." + Random.Shared.Next(500, 999);
        string jobDir = Path.Combine(updaterTempRoot, $"test-{Guid.NewGuid():N}");
        string profileDir = CreateTempDirectory();
        string installDir = Path.Combine(profileDir, "install");
        Directory.CreateDirectory(jobDir);
        Directory.CreateDirectory(installDir);

        byte[] validIdentityExe = File.ReadAllBytes(typeof(AppSelfUpdater).Assembly.Location);
        string targetExe = Path.Combine(installDir, UpdatePackageApplier.ExeFileName);
        File.WriteAllBytes(targetExe, validIdentityExe);
        string targetDll = Path.Combine(installDir, FridaGadgetAssets.DllFileName);
        File.WriteAllText(targetDll, "old-gadget-dll");
        byte[] upgradedGadgetBytes = Encoding.UTF8.GetBytes("upgraded-frida-gadget-payload-for-future-release");

        string zipPath = Path.Combine(jobDir, WindowsRelease.GetPackageFileName(tag, WindowsRelease.CurrentPackageArch));
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var exeEntry = archive.CreateEntry(UpdatePackageApplier.ExeFileName, CompressionLevel.NoCompression);
            using (var stream = exeEntry.Open()) stream.Write(validIdentityExe);
            var dllEntry = archive.CreateEntry(FridaGadgetAssets.RelativeDllPath, CompressionLevel.NoCompression);
            using (var stream = dllEntry.Open()) stream.Write(upgradedGadgetBytes);
        }
        var (sha, signature, publicKeys) = SignTestZip(zipPath, tag);
        string resultDir = Path.Combine(profileDir, "RemoteBuddy");
        Directory.CreateDirectory(resultDir);
        string resultPath = Path.Combine(resultDir, AppSelfUpdater.ResultFileName);
        string jobPath = Path.Combine(jobDir, AppSelfUpdater.JobFileName);
        var job = new AppSelfUpdater.UpdateJob
        {
            Tag = tag,
            PackageArch = WindowsRelease.CurrentPackageArch,
            ZipPath = zipPath,
            Sha256 = sha,
            Signature = signature,
            InstallDirectory = installDir,
            ExeFileName = UpdatePackageApplier.ExeFileName,
            LaunchArgs = [],
            OldPid = int.MaxValue,
            TempDirectory = jobDir,
            ResultPath = resultPath
        };
        File.WriteAllText(jobPath, System.Text.Json.JsonSerializer.Serialize(job));

        try
        {
            AppSelfUpdater.ApplyUpdate(jobPath, (exe, _, _) =>
            {
                var probe = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit 0")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                return System.Diagnostics.Process.Start(probe);
            }, trustedPublicKeys: publicKeys);

            Assert.Contains("\"Success\":true", File.ReadAllText(resultPath));
            Assert.Equal(upgradedGadgetBytes, File.ReadAllBytes(targetDll));
            Assert.False(File.Exists(targetDll + UpdatePackageApplier.BackupSuffix));
            Assert.False(File.Exists(targetExe + UpdatePackageApplier.BackupSuffix));
        }
        finally
        {
            if (Directory.Exists(jobDir)) Directory.Delete(jobDir, recursive: true);
            if (Directory.Exists(profileDir)) Directory.Delete(profileDir, recursive: true);
        }
    }

    [Fact]
    public void ApplyUpdateRejectsUntrustedOrTamperedSignature()
    {
        string updaterTempRoot = Path.Combine(Path.GetTempPath(), "RemoteBuddy-Updates");
        string tag = "v26-12-23." + Random.Shared.Next(500, 999);
        string jobDir = Path.Combine(updaterTempRoot, $"test-{Guid.NewGuid():N}");
        string profileDir = CreateTempDirectory();
        string installDir = Path.Combine(profileDir, "install");
        Directory.CreateDirectory(jobDir);
        Directory.CreateDirectory(installDir);

        byte[] validIdentityExe = File.ReadAllBytes(typeof(AppSelfUpdater).Assembly.Location);
        byte[] originalExe = [.. validIdentityExe, .. Encoding.UTF8.GetBytes("original")];
        string targetExe = Path.Combine(installDir, UpdatePackageApplier.ExeFileName);
        File.WriteAllBytes(targetExe, originalExe);
        string targetDll = Path.Combine(installDir, FridaGadgetAssets.DllFileName);
        File.WriteAllText(targetDll, "old-gadget-dll");

        string zipPath = Path.Combine(jobDir, WindowsRelease.GetPackageFileName(tag, WindowsRelease.CurrentPackageArch));
        using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            var exeEntry = archive.CreateEntry(UpdatePackageApplier.ExeFileName, CompressionLevel.NoCompression);
            using (var stream = exeEntry.Open()) stream.Write(validIdentityExe);
            var dllEntry = archive.CreateEntry(FridaGadgetAssets.RelativeDllPath, CompressionLevel.NoCompression);
            using (var stream = dllEntry.Open()) stream.Write(Encoding.UTF8.GetBytes("tampered-dll"));
        }
        var (sha, signature, _) = SignTestZip(zipPath, tag);
        var (_, _, differentKeys) = SignTestZip(zipPath, tag);
        string resultDir = Path.Combine(profileDir, "RemoteBuddy");
        Directory.CreateDirectory(resultDir);
        string resultPath = Path.Combine(resultDir, AppSelfUpdater.ResultFileName);
        string jobPath = Path.Combine(jobDir, AppSelfUpdater.JobFileName);
        var job = new AppSelfUpdater.UpdateJob
        {
            Tag = tag,
            PackageArch = WindowsRelease.CurrentPackageArch,
            ZipPath = zipPath,
            Sha256 = sha,
            Signature = signature,
            InstallDirectory = installDir,
            ExeFileName = UpdatePackageApplier.ExeFileName,
            LaunchArgs = [],
            OldPid = int.MaxValue,
            TempDirectory = jobDir,
            ResultPath = resultPath
        };
        File.WriteAllText(jobPath, System.Text.Json.JsonSerializer.Serialize(job));

        var launched = new List<string>();
        try
        {
            // Signature verification fails before replacement, but the worker still
            // relaunches the existing executable so the user is not left without an app.
            // Use a controlled probe instead of executing the synthetic EXE bytes.
            AppSelfUpdater.ApplyUpdate(
                jobPath,
                launchReplacement: (exe, _, _) =>
                {
                    launched.Add(exe);
                    var probe = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c exit 0")
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    var process = System.Diagnostics.Process.Start(probe);
                    process?.WaitForExit(5000);
                    return process;
                },
                trustedPublicKeys: differentKeys);

            Assert.Contains("\"Success\":false", File.ReadAllText(resultPath));
            Assert.Equal(originalExe, File.ReadAllBytes(targetExe));
            Assert.Equal("old-gadget-dll", File.ReadAllText(targetDll));
            Assert.Equal([targetExe], launched);
        }
        finally
        {
            if (Directory.Exists(jobDir)) Directory.Delete(jobDir, recursive: true);
            if (Directory.Exists(profileDir)) Directory.Delete(profileDir, recursive: true);
        }
    }

    private static (string ZipSha256, WindowsUpdateSignature Signature, IReadOnlyDictionary<string, string> PublicKeys) SignTestZip(
        string zipPath,
        string tag,
        string keyId = UpdateSignatureVerifier.DefaultKeyId)
    {
        byte[] zipBytes = File.ReadAllBytes(zipPath);
        string zipSha256 = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            foreach (var entry in archive.Entries)
            {
                string name = entry.FullName.Replace('\\', '/');
                if (name.EndsWith('/')) continue;
                if (UpdateSignatureVerifier.RequiredSignedFiles.Contains(name, StringComparer.Ordinal))
                {
                    using var stream = entry.Open();
                    files[name] = UpdateSignatureVerifier.ComputeStreamSha256(stream);
                }
            }
        }
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string publicKeyBase64 = Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
        byte[] payload = UpdateSignatureVerifier.BuildCanonicalPayload(
            keyId, tag, Path.GetFileName(zipPath), zipBytes.LongLength, zipSha256, files);
        byte[] sigBytes = ecdsa.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        var signature = new WindowsUpdateSignature(
            UpdateSignatureVerifier.SupportedVersion,
            UpdateSignatureVerifier.SupportedAlgorithm,
            keyId,
            files,
            Convert.ToBase64String(sigBytes));
        return (zipSha256, signature, new Dictionary<string, string>(StringComparer.Ordinal) { [keyId] = publicKeyBase64 });
    }

    private static WindowsUpdateSignature CreateDummySignature() => new(
        UpdateSignatureVerifier.SupportedVersion,
        UpdateSignatureVerifier.SupportedAlgorithm,
        UpdateSignatureVerifier.DefaultKeyId,
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [UpdatePackageApplier.ExeFileName] = new string('1', 64),
            [FridaGadgetAssets.DllFileName] = new string('2', 64)
        },
        Convert.ToBase64String(new byte[] { 1, 2, 3, 4 }));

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
