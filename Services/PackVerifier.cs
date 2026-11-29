using System.Security.Cryptography;
using Ryreap.ModLoader.Models;

namespace Ryreap.ModLoader.Services;

public static class PackVerifier
{
    public static async Task<PackVerificationResult> VerifyAsync(PackManifest manifest, string packDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(packDirectory);

        var root = Path.GetFullPath(packDirectory);
        var results = new List<FileVerificationResult>();
        foreach (var file in manifest.Files)
            results.Add(await VerifyFileAsync(root, file, cancellationToken));

        return new PackVerificationResult(results);
    }

    public static async Task<FileVerificationResult> VerifyFileAsync(string packDirectory, PackFile file, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(file.Path) || string.IsNullOrWhiteSpace(file.Sha256))
            return new FileVerificationResult(file.Path, false, "File path and SHA-256 are required.");

        string candidate;
        try
        {
            candidate = GetSafePackPath(packDirectory, file.Path);
        }
        catch (ArgumentException exception)
        {
            return new FileVerificationResult(file.Path, false, exception.Message);
        }

        if (!File.Exists(candidate))
            return new FileVerificationResult(file.Path, false, "File is missing.");

        var fileInfo = new FileInfo(candidate);
        if (file.SizeBytes is long expectedSize && fileInfo.Length != expectedSize)
            return new FileVerificationResult(file.Path, false, $"Size mismatch: expected {expectedSize}, got {fileInfo.Length}.");

        try
        {
            await using var stream = File.OpenRead(candidate);
            var hash = await SHA256.HashDataAsync(stream, cancellationToken);
            var expected = NormalizeHex(file.Sha256);
            return CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(expected))
                ? new FileVerificationResult(file.Path, true)
                : new FileVerificationResult(file.Path, false, "SHA-256 mismatch.");
        }
        catch (ArgumentException exception)
        {
            return new FileVerificationResult(file.Path, false, exception.Message);
        }
    }

    private static string GetSafePackPath(string packDirectory, string relativePath)
    {
        var root = Path.GetFullPath(packDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var candidate = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Pack file path escapes the pack directory.");
        return candidate;
    }

    private static string NormalizeHex(string value)
    {
        var normalized = value.Replace("-", string.Empty, StringComparison.Ordinal).Trim();
        if (normalized.Length != 64 || normalized.Any(character => !Uri.IsHexDigit(character)))
            throw new ArgumentException("SHA-256 must be 64 hexadecimal characters.");
        return normalized;
    }
}
