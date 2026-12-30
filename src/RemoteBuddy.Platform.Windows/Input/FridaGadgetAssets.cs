// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace RemoteBuddy.Platform.Windows.Input;

/// <summary>
/// Pinned official Frida Gadget 17.15.3 metadata (Windows x86_64 and ARM64) and lookup helpers.
/// </summary>
public static class FridaGadgetAssets
{
    public const string Version = "17.15.3";
    public const string X64ArchiveName = "frida-gadget-17.15.3-windows-x86_64.dll.xz";
    public const string X64ArchiveSha256 = "b566d70189b6d551ad8f4e0bea24de08a3d4c0f559bb35b2bdb67d45182240c2";
    public const string X64DllSha256 = "6fca4007b2284c765a6c15c967a741f536b5865bf83867326a54029a3b752748";
    public const string Arm64ArchiveName = "frida-gadget-17.15.3-windows-arm64.dll.xz";
    public const string Arm64ArchiveSha256 = "17ade780ea883255acc1eedf57924ddab673c93d8468b5bd539c3264600fa710";
    public const string Arm64DllSha256 = "0660635b8b9d0079a4b213d08ced852bcad0735912bd217ecf3d1520656b74fd";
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
