// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32;
using RemoteBuddy.Core.Localization;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.Services;

public sealed record UnknownHogpDllInfo(
    string ModulePath,
    string Sha256,
    string FileVersion,
    string ProductVersion,
    string WindowsBuild,
    string AppVersion,
    string DllArchitecture = "unknown",
    string ProcessArchitecture = "unknown");

/// <summary>
/// Helps users report an unrecognized microsoft.bluetooth.profiles.hidovergatt.dll build:
/// prepares a verified local copy for drag-and-drop attachment and opens a prefilled
/// GitHub issue. No file is uploaded automatically by the application.
/// </summary>
public static class UnknownHogpDllReporter
{
    public const string DllFileName = "microsoft.bluetooth.profiles.hidovergatt.dll";

    public static UnknownHogpDllInfo? Inspect(string? modulePath = null)
    {
        string path = string.IsNullOrWhiteSpace(modulePath)
            ? HidOverGattLayouts.DefaultModulePath
            : modulePath;
        if (!OperatingSystem.IsWindows() || !File.Exists(path))
            return null;

        try
        {
            if (HidOverGattLayouts.TryResolveFromFile(path, out _, out string sha256, out ushort peMachine) ||
                string.IsNullOrWhiteSpace(sha256) || sha256.Length < 12)
                return null;

            Architecture currentArch = RuntimeInformation.ProcessArchitecture;
            if (peMachine != 0 && peMachine != HidOverGattLayouts.ExpectedPeMachine(currentArch))
                return null;

            var version = FileVersionInfo.GetVersionInfo(path);
            string appVersion = Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? "unknown";
            string dllArch = peMachine != 0 ? HidOverGattLayouts.FormatPeMachine(peMachine) : "unknown";
            string appArch = FridaGadgetAssets.GetArchToken(currentArch);
            return new UnknownHogpDllInfo(
                path,
                sha256,
                string.IsNullOrWhiteSpace(version.FileVersion) ? "unknown" : version.FileVersion,
                string.IsNullOrWhiteSpace(version.ProductVersion) ? "unknown" : version.ProductVersion,
                ReadWindowsBuild(),
                appVersion,
                dllArch,
                appArch);
        }
        catch
        {
            return null;
        }
    }

    public static bool TryComputeSha256(string path, out string sha256Hex)
    {
        sha256Hex = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return false;

        try
        {
            using var stream = File.OpenRead(path);
            sha256Hex = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Copies a user-selected DLL into a dedicated upload folder only when its SHA-256
    /// matches the currently loaded system module, so the issue always describes the
    /// exact binary the user intends to attach.
    /// </summary>
    public static string? PrepareUploadCopy(string selectedPath, string expectedSha256, string? uploadRoot = null)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256) ||
            expectedSha256.Length < 12 ||
            !TryComputeSha256(selectedPath, out string actualSha256) ||
            !string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            return null;

        string root = uploadRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "RemoteBuddy", "hogp-dll-uploads");
        string directory = Path.Combine(root, expectedSha256[..12].ToLowerInvariant());
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, DllFileName);

        string tmp = $"{target}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(selectedPath, tmp, overwrite: true);
            File.Move(tmp, target, overwrite: true);
            return target;
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    /// <summary>
    /// Opens File Explorer with <paramref name="path"/> selected so the user can
    /// drag the verified DLL into the GitHub issue editor.
    /// </summary>
    public static bool TryRevealFile(string path)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return false;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{path}\"",
                UseShellExecute = true
            };
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string BuildIssueTitle(UnknownHogpDllInfo info)
    {
        string archSuffix = !string.IsNullOrWhiteSpace(info.DllArchitecture) &&
            !string.Equals(info.DllArchitecture, "unknown", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(info.DllArchitecture, "x64", StringComparison.OrdinalIgnoreCase)
            ? $" [{info.DllArchitecture}]"
            : string.Empty;
        return AppLocalization.IsChinese
            ? $"新增 hidovergatt.dll 布局支持{archSuffix}：{info.FileVersion} ({info.Sha256[..12]})"
            : $"Add hidovergatt.dll layout{archSuffix}: {info.FileVersion} ({info.Sha256[..12]})";
    }

    public static string BuildIssueBody(UnknownHogpDllInfo info)
    {
        string shaLine = $"- SHA-256: `{info.Sha256}`";
        string versionLine = $"- File version: `{info.FileVersion}` / product version: `{info.ProductVersion}`";
        string archLine = $"- Architecture: `{info.DllArchitecture}` (app: `{info.ProcessArchitecture}`)";
        string windowsLine = $"- Windows build: `{info.WindowsBuild}`";
        string appLine = $"- Remote Buddy version: `{info.AppVersion}`";
        string pathLine = $"- System module path: `{info.ModulePath}`";

        if (AppLocalization.IsChinese)
        {
            return string.Join("\n",
                "### 未识别的蓝牙 HID-over-GATT 驱动（请求添加布局）",
                "",
                "Windows 更新后系统的 `microsoft.bluetooth.profiles.hidovergatt.dll` 未命中内置布局表，导致 Frida HOGP 主力拦截路径无法启用（目前仅保留 UMDF_COPY_IOCTL 兜底）。",
                "",
                $"请将 `{info.ModulePath}` **拖入本 issue 编辑器作为附件**（GitHub 支持将文件直接拖入输入框上传），或提供可下载的公开链接，以便我们分析 `HogpGattAdapter::OnReportValueChanged` 的新 RVA 与 MAC 偏移并发布升级。",
                "",
                shaLine, versionLine, archLine, windowsLine, appLine, pathLine,
                "",
                "> 该文件为 Microsoft 系统组件，仅用于分析函数偏移；请勿上传包含个人数据的文件。可在「权限与驱动」页点击「复制诊断信息」并粘贴相关日志。");
        }

        return string.Join("\n",
            "### Unrecognized Bluetooth HID-over-GATT driver (layout request)",
            "",
            "The system `microsoft.bluetooth.profiles.hidovergatt.dll` after a Windows update does not match the built-in layout table, so the primary Frida HOGP hook cannot be installed (only the UMDF_COPY_IOCTL fallback remains).",
            "",
            $"Please **drag `{info.ModulePath}` into this issue editor as an attachment** (GitHub supports dropping a file into the comment box), or provide a publicly downloadable link, so we can determine the new `HogpGattAdapter::OnReportValueChanged` RVA and MAC offset and ship an update.",
            "",
            shaLine, versionLine, archLine, windowsLine, appLine, pathLine,
            "",
            "> This file is a Microsoft system component used only to analyze function offsets. Please do not attach files containing personal data. You may paste the diagnostics from the Permissions & Drivers page.");
    }

    public static string BuildIssueUrl(UnknownHogpDllInfo info)
    {
        string title = Uri.EscapeDataString(BuildIssueTitle(info));
        string body = Uri.EscapeDataString(BuildIssueBody(info));
        return $"{AppLinks.GitHubUrl}/issues/new?title={title}&body={body}&labels=bug%2Cwindows-hid";
    }

    private static string ReadWindowsBuild()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string? build = key?.GetValue("CurrentBuild")?.ToString();
            string? ubr = key?.GetValue("UBR")?.ToString();
            if (!string.IsNullOrWhiteSpace(build))
                return string.IsNullOrWhiteSpace(ubr) ? build : $"{build}.{ubr}";
        }
        catch { }
        return Environment.OSVersion.Version.ToString();
    }
}
