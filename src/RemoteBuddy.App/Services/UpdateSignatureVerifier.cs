// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RemoteBuddy.Platform.Windows.Input;

namespace RemoteBuddy.App.Services;

internal sealed record WindowsUpdateSignature(
    int Version,
    string Algorithm,
    string KeyId,
    IReadOnlyDictionary<string, string> Files,
    string Value);

internal static class UpdateSignatureVerifier
{
    internal const int SupportedVersion = 1;
    internal const string SupportedAlgorithm = "ecdsa-p256-sha256";
    internal const string DefaultKeyId = "v1";
    internal const string PublicKeyMetadataKey = "UpdateSigningPublicKey";
    internal const string KeyIdMetadataKey = "UpdateSigningKeyId";
    internal const string PreviousPublicKeyMetadataKey = "UpdateSigningPublicKeyPrevious";
    internal const string PreviousKeyIdMetadataKey = "UpdateSigningKeyIdPrevious";

    internal static readonly string[] RequiredSignedFiles =
    [
        UpdatePackageApplier.ExeFileName,
        FridaGadgetAssets.DllFileName
    ];

    private static readonly Regex KeyIdRegex = new(@"^[a-zA-Z0-9._-]{1,32}$", RegexOptions.Compiled);

    internal static IReadOnlyDictionary<string, string> GetPinnedPublicKeys()
    {
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        var metadata = typeof(UpdateSignatureVerifier).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .Where(a => !string.IsNullOrWhiteSpace(a.Value))
            .ToDictionary(a => a.Key, a => a.Value!.Trim(), StringComparer.Ordinal);

        if (metadata.TryGetValue(PublicKeyMetadataKey, out string? primaryKey) && !string.IsNullOrWhiteSpace(primaryKey))
        {
            string primaryKeyId = metadata.TryGetValue(KeyIdMetadataKey, out string? configuredId) &&
                                  IsValidKeyId(configuredId)
                ? configuredId
                : DefaultKeyId;
            keys[primaryKeyId] = primaryKey;
        }

        if (metadata.TryGetValue(PreviousPublicKeyMetadataKey, out string? previousKey) &&
            !string.IsNullOrWhiteSpace(previousKey) &&
            metadata.TryGetValue(PreviousKeyIdMetadataKey, out string? previousKeyId) &&
            IsValidKeyId(previousKeyId))
        {
            keys.TryAdd(previousKeyId, previousKey);
        }

        return keys;
    }

    internal static bool IsValidKeyId(string? keyId) =>
        !string.IsNullOrEmpty(keyId) && KeyIdRegex.IsMatch(keyId);

    internal static byte[] BuildCanonicalPayload(
        string keyId,
        string tag,
        string packageName,
        long packageSize,
        string packageSha256,
        IReadOnlyDictionary<string, string> files)
    {
        var sb = new StringBuilder();
        sb.Append("remote-buddy-windows-update-v1\n");
        sb.Append("key-id:").Append(keyId).Append('\n');
        sb.Append("tag:").Append(tag).Append('\n');
        sb.Append("package:").Append(packageName).Append('\n');
        sb.Append("package-size:").Append(packageSize).Append('\n');
        sb.Append("package-sha256:").Append(packageSha256.ToLowerInvariant()).Append('\n');
        foreach (string path in files.Keys.OrderBy(static k => k, StringComparer.Ordinal))
        {
            sb.Append("file:").Append(path).Append(':').Append(files[path].ToLowerInvariant()).Append('\n');
        }
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    internal static WindowsUpdateSignature ParseManifestSignature(JsonElement signatureElement) =>
        ParseCore(signatureElement, valuePropertyName: "value");

    internal static WindowsUpdateSignature ParseReleaseSignatureAsset(
        JsonElement root,
        string expectedTag,
        string expectedPackageName,
        long expectedPackageSize,
        string expectedPackageSha256)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Release signature asset must be a JSON object.");

        string? tag = ReadString(root, "tag");
        if (!string.Equals(tag, expectedTag, StringComparison.Ordinal))
            throw new InvalidDataException("Release signature tag mismatch.");

        if (!root.TryGetProperty("package", out var pkg) || pkg.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Release signature asset is missing package metadata.");

        string? pkgName = ReadString(pkg, "name");
        if (!string.Equals(pkgName, expectedPackageName, StringComparison.Ordinal))
            throw new InvalidDataException("Release signature package name mismatch.");

        if (!pkg.TryGetProperty("size", out var sizeElement) || sizeElement.ValueKind != JsonValueKind.Number ||
            !sizeElement.TryGetInt64(out long pkgSize) || pkgSize != expectedPackageSize)
            throw new InvalidDataException("Release signature package size mismatch.");

        string? pkgSha = WindowsRelease.NormalizeSha256(ReadString(pkg, "sha256"));
        if (!string.Equals(pkgSha, expectedPackageSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Release signature package SHA-256 mismatch.");

        return ParseCore(root, valuePropertyName: "signature");
    }

    private static WindowsUpdateSignature ParseCore(JsonElement element, string valuePropertyName)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Update signature must be a JSON object.");

        if (!element.TryGetProperty("version", out var versionEl) || versionEl.ValueKind != JsonValueKind.Number ||
            !versionEl.TryGetInt32(out int version) || version != SupportedVersion)
            throw new InvalidDataException("Unsupported update signature version.");

        string? algorithm = ReadString(element, "algorithm");
        if (!string.Equals(algorithm, SupportedAlgorithm, StringComparison.Ordinal))
            throw new InvalidDataException("Unsupported update signature algorithm.");

        string? keyId = ReadString(element, "keyId");
        if (!IsValidKeyId(keyId))
            throw new InvalidDataException("Invalid update signature keyId.");

        string? sigValue = ReadString(element, valuePropertyName)?.Trim();
        if (string.IsNullOrEmpty(sigValue))
            throw new InvalidDataException("Missing update signature value.");

        if (!element.TryGetProperty("files", out var filesEl) || filesEl.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Missing signed file hashes.");

        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var prop in filesEl.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.String)
                throw new InvalidDataException("Signed file hash must be a string.");
            if (!IsSafeSignedFilePath(prop.Name))
                throw new InvalidDataException($"Invalid signed file path: {prop.Name}");
            string? sha = WindowsRelease.NormalizeSha256(prop.Value.GetString());
            if (sha is null)
                throw new InvalidDataException($"Invalid SHA-256 for signed file {prop.Name}.");
            files[prop.Name] = sha;
        }

        foreach (string required in RequiredSignedFiles)
        {
            if (!files.ContainsKey(required))
                throw new InvalidDataException($"Update signature is missing required binary entry: {required}");
        }

        return new WindowsUpdateSignature(version, algorithm!, keyId!, files, sigValue);
    }

    internal static bool IsSafeSignedFilePath(string path)
    {
        if (string.IsNullOrEmpty(path) || path.StartsWith('/') || path.Contains('\\'))
            return false;
        foreach (string segment in path.Split('/'))
        {
            if (string.IsNullOrEmpty(segment) || segment is "." or "..")
                return false;
        }
        return true;
    }

    internal static bool VerifySignatureMetadata(
        string tag,
        string packageName,
        long packageSize,
        string packageSha256,
        WindowsUpdateSignature? signature,
        IReadOnlyDictionary<string, string>? publicKeys = null)
    {
        if (signature is null ||
            signature.Version != SupportedVersion ||
            !string.Equals(signature.Algorithm, SupportedAlgorithm, StringComparison.Ordinal) ||
            !IsValidKeyId(signature.KeyId) ||
            string.IsNullOrWhiteSpace(signature.Value) ||
            !WindowsRelease.IsSha256Hex(packageSha256) ||
            packageSize <= 0 ||
            signature.Files is null)
        {
            return false;
        }

        foreach (string required in RequiredSignedFiles)
        {
            if (!signature.Files.TryGetValue(required, out string? requiredSha) ||
                !WindowsRelease.IsSha256Hex(requiredSha))
            {
                return false;
            }
        }

        foreach (var (relPath, fileSha) in signature.Files)
        {
            if (!IsSafeSignedFilePath(relPath) || !WindowsRelease.IsSha256Hex(fileSha))
                return false;
        }

        var keys = publicKeys ?? GetPinnedPublicKeys();
        if (!keys.TryGetValue(signature.KeyId, out string? publicKeyRaw) ||
            string.IsNullOrWhiteSpace(publicKeyRaw))
        {
            return false;
        }

        byte[] sigBytes;
        try
        {
            sigBytes = Convert.FromBase64String(signature.Value.Trim());
        }
        catch (FormatException)
        {
            return false;
        }

        if (sigBytes.Length == 0)
            return false;

        byte[] payload = BuildCanonicalPayload(
            signature.KeyId, tag, packageName, packageSize, packageSha256, signature.Files);

        try
        {
            using var ecdsa = ImportPublicKey(publicKeyRaw);
            return ecdsa.VerifyData(
                payload, sigBytes, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    internal static void VerifyZipSignedFiles(string zipPath, WindowsUpdateSignature signature)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            string normalized = entry.FullName.Replace('\\', '/');
            if (normalized.EndsWith('/')) continue;
            entries[normalized] = entry;
        }

        foreach (var (relPath, expectedSha256) in signature.Files)
        {
            if (!entries.TryGetValue(relPath, out var entry))
                throw new InvalidDataException($"Signed binary {relPath} is missing from the update package.");

            using var stream = entry.Open();
            string actualSha256 = ComputeStreamSha256(stream);
            if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Signed binary {relPath} SHA-256 mismatch.");
        }
    }

    internal static void VerifyExtractedBinarySha256(string filePath, string expectedSha256, string displayName)
    {
        if (!File.Exists(filePath))
            throw new InvalidDataException($"Signed binary {displayName} was not extracted.");

        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: false);
        string actual = ComputeStreamSha256(stream);
        if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Extracted binary {displayName} SHA-256 mismatch.");
    }

    internal static string ComputeStreamSha256(Stream stream)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            hash.AppendData(buffer, 0, read);
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static ECDsa ImportPublicKey(string rawKey)
    {
        string trimmed = rawKey.Trim();
        var ecdsa = ECDsa.Create();
        try
        {
            if (trimmed.Contains("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal))
            {
                ecdsa.ImportFromPem(trimmed);
            }
            else
            {
                string compact = string.Concat(trimmed.Where(static c => !char.IsWhiteSpace(c)));
                byte[] der = Convert.FromBase64String(compact);
                ecdsa.ImportSubjectPublicKeyInfo(der, out _);
            }
            return ecdsa;
        }
        catch
        {
            ecdsa.Dispose();
            throw;
        }
    }

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
