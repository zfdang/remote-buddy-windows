// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace RemoteBuddy.Platform.Windows.Input;

/// <summary>
/// Pinned QuickJS-only Frida Gadget 17.32.3 metadata (Windows x86_64 and ARM64) and lookup helpers.
/// </summary>
public static class FridaGadgetAssets
{
    public const string Version = "17.32.3";
    public const string X64ArchiveName = "frida-gadget-17.32.3-qjs-windows-x86_64.dll.xz";
    public const string X64ArchiveSha256 = "79cef9a3e446b234caa88a2a5b65464e1ee8f3ee9e4540be09a210212d2f2fe9";
    public const string X64DllSha256 = "ee48ff97e478a08eda8805fe702b721a40eb245fbc279aa881693b389c125390";
    public const string Arm64ArchiveName = "frida-gadget-17.32.3-qjs-windows-arm64.dll.xz";
    public const string Arm64ArchiveSha256 = "245031fc16b9ea2f20daf5f10cb8628c8b4647831a082245f507d5ff75085072";
    public const string Arm64DllSha256 = "ebf16c91b07d8d5457fa28b86e00cd16480ca884ecca73491184bc1d9e21c02e";
    public const string DllFileName = "RemoteBuddyHidTap.dll";
    public const string ConfigFileName = "RemoteBuddyHidTap.config";
    public const string ScriptFileName = "remote_buddy_hid_tap.js";
    public const string RelativeDllPath = DllFileName;

    public static string ArchiveName => GetArchiveName(RuntimeInformation.ProcessArchitecture);
    public static string ArchiveSha256 => GetArchiveSha256(RuntimeInformation.ProcessArchitecture);
    public static string DllSha256 => GetDllSha256(RuntimeInformation.ProcessArchitecture);
    public static string CurrentArchToken => GetArchToken(RuntimeInformation.ProcessArchitecture);

    public static bool IsSupportedArchitecture(Architecture architecture) =>
        architecture is Architecture.X64 or Architecture.Arm64;

    public static string GetArchToken(Architecture architecture) =>
        architecture == Architecture.Arm64 ? "arm64" : "x64";

    public static string GetArchiveName(Architecture architecture) =>
        architecture == Architecture.Arm64 ? Arm64ArchiveName : X64ArchiveName;

    public static string GetArchiveSha256(Architecture architecture) =>
        architecture == Architecture.Arm64 ? Arm64ArchiveSha256 : X64ArchiveSha256;

    public static string GetDllSha256(Architecture architecture) =>
        architecture == Architecture.Arm64 ? Arm64DllSha256 : X64DllSha256;

    public static string? FindBundledDllPath(string? baseDirectory = null)
    {
        string root = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        string candidate = Path.Combine(root, DllFileName);
        return File.Exists(candidate) ? candidate : null;
    }

    public static string ComputeFileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool VerifyDllHash(string path, out string actualSha256) =>
        VerifyDllHash(path, RuntimeInformation.ProcessArchitecture, out actualSha256);

    public static bool VerifyDllHash(string path, Architecture architecture, out string actualSha256)
    {
        actualSha256 = ComputeFileSha256(path);
        return string.Equals(actualSha256, GetDllSha256(architecture), StringComparison.OrdinalIgnoreCase);
    }
}
