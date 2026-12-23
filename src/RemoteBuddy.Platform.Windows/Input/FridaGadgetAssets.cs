// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Security.Cryptography;

namespace RemoteBuddy.Platform.Windows.Input;

/// <summary>
/// Pinned official Frida Gadget 17.15.3 (Windows x86_64) metadata and lookup helpers.
/// </summary>
public static class FridaGadgetAssets
{
    public const string Version = "17.15.3";
    public const string ArchiveName = "frida-gadget-17.15.3-windows-x86_64.dll.xz";
    public const string ArchiveSha256 = "b566d70189b6d551ad8f4e0bea24de08a3d4c0f559bb35b2bdb67d45182240c2";
    public const string DllFileName = "RemoteBuddyHidTap.dll";
    public const string DllSha256 = "6fca4007b2284c765a6c15c967a741f536b5865bf83867326a54029a3b752748";
    public const string ConfigFileName = "RemoteBuddyHidTap.config";
    public const string ScriptFileName = "remote_buddy_hid_tap.js";
    public const string RelativeDllPath = "native/RemoteBuddyHidTap.dll";

    public static string? FindBundledDllPath(string? baseDirectory = null)
    {
        string root = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
        string candidate = Path.Combine(root, "native", DllFileName);
        return File.Exists(candidate) ? candidate : null;
    }

    public static string ComputeFileSha256(string path)
    {
        using var stream = File.OpenRead(path);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool VerifyDllHash(string path, out string actualSha256)
    {
        actualSha256 = ComputeFileSha256(path);
        return string.Equals(actualSha256, DllSha256, StringComparison.OrdinalIgnoreCase);
    }
}
