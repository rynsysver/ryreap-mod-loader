using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ryreap.ModLoader.Models;

namespace Ryreap.ModLoader.Services;

public sealed class PackInstallService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly Regex PackIdPattern = new("^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant);
    private readonly string _packsDirectory;

    public PackInstallService(string packsDirectory) => _packsDirectory = Path.GetFullPath(packsDirectory);

    public async Task<PackInstallResult> InstallAsync(string sourcePath, bool replaceExisting, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath)) throw new PackInstallException("Choose a pack folder or .zip file first.");
        Directory.CreateDirectory(_packsDirectory);
        var staging = Path.Combine(Path.GetTempPath(), $"ryreap-pack-{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(staging);
            var packRoot = await StageSourceAsync(sourcePath, staging, cancellationToken);
            var manifest = await LoadAndValidateAsync(packRoot, cancellationToken);
            var verification = await PackVerifier.VerifyAsync(manifest, packRoot, cancellationToken);
            if (!verification.IsValid)
                throw new PackInstallException(string.Join(Environment.NewLine, verification.Files.Where(file => !file.IsValid).Select(file => $"{file.RelativePath}: {file.Error}")));

            var destination = Path.Combine(_packsDirectory, manifest.Id);
            if (Directory.Exists(destination) && !replaceExisting)
                throw new PackConflictException(manifest, destination);

            var preparedDestination = Path.Combine(_packsDirectory, $".staging-{manifest.Id}-{Guid.NewGuid():N}");
            CopyDirectory(packRoot, preparedDestination);
            if (Directory.Exists(destination))
            {
                var backup = Path.Combine(_packsDirectory, $".backup-{manifest.Id}-{Guid.NewGuid():N}");
                Directory.Move(destination, backup);
                try
                {
                    Directory.Move(preparedDestination, destination);
                    Directory.Delete(backup, recursive: true);
                }
                catch
                {
                    if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true);
                    Directory.Move(backup, destination);
                    throw;
                }
            }
            else
            {
                Directory.Move(preparedDestination, destination);
            }

            return new PackInstallResult(manifest, destination);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private static async Task<string> StageSourceAsync(string sourcePath, string staging, CancellationToken cancellationToken)
    {
        var fullSource = Path.GetFullPath(sourcePath);
        if (File.Exists(fullSource))
        {
            if (!string.Equals(Path.GetExtension(fullSource), ".zip", StringComparison.OrdinalIgnoreCase))
                throw new PackInstallException("Pack archives must be .zip files.");
            ExtractZipSafely(fullSource, staging);
            var manifests = Directory.EnumerateFiles(staging, "pack.json", SearchOption.AllDirectories).ToList();
            if (manifests.Count != 1) throw new PackInstallException("The archive must contain exactly one pack.json.");
            var root = Path.GetDirectoryName(manifests[0])!;
            if (Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories).Any(file => !IsWithin(file, root)))
                throw new PackInstallException("The archive contains files outside the folder containing pack.json.");
            return root;
        }

        if (!Directory.Exists(fullSource)) throw new PackInstallException("The selected pack source no longer exists.");
        if (!File.Exists(Path.Combine(fullSource, "pack.json")))
            throw new PackInstallException("The selected folder must directly contain pack.json.");
        CopyDirectory(fullSource, staging);
        await Task.CompletedTask;
        return staging;
    }

    private static void ExtractZipSafely(string archivePath, string destination)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            if (IsSymlink(entry) || !IsSafeRelativePath(entry.FullName))
                throw new PackInstallException($"Unsafe archive entry: {entry.FullName}");
            var target = SafePath(destination, entry.FullName);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: false);
        }
    }

    private static async Task<PackManifest> LoadAndValidateAsync(string packRoot, CancellationToken cancellationToken)
    {
        var manifestPath = Path.Combine(packRoot, "pack.json");
        await using var stream = File.OpenRead(manifestPath);
        var manifest = await JsonSerializer.DeserializeAsync<PackManifest>(stream, JsonOptions, cancellationToken)
            ?? throw new PackInstallException("pack.json is empty or invalid.");
        if (!IsValidPackId(manifest.Id))
            throw new PackInstallException("Pack id is required and may contain only letters, numbers, dots, underscores, and hyphens (and can't be only dots).");
        if (string.IsNullOrWhiteSpace(manifest.Name) || string.IsNullOrWhiteSpace(manifest.Version) || string.IsNullOrWhiteSpace(manifest.GameBuild))
            throw new PackInstallException("Pack id, name, version, and gameBuild are required.");

        var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            if (!IsSafeRelativePath(file.Path)) throw new PackInstallException($"Unsafe manifest path: {file.Path}");
            var normalized = NormalizeRelative(file.Path);
            if (!expected.Add(normalized)) throw new PackInstallException($"Manifest lists {file.Path} more than once.");
        }

        var actual = Directory.EnumerateFiles(packRoot, "*", SearchOption.AllDirectories)
            .Select(path => NormalizeRelative(Path.GetRelativePath(packRoot, path)))
            .Where(path => !string.Equals(path, "pack.json", StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!actual.SetEquals(expected))
            throw new PackInstallException("Every packed file must be listed exactly once in pack.json with its SHA-256 and size.");

        // Packs are data-only: refuse programs and scripts by extension or by header, for every install source.
        foreach (var path in Directory.EnumerateFiles(packRoot, "*", SearchOption.AllDirectories))
        {
            var relative = NormalizeRelative(Path.GetRelativePath(packRoot, path));
            if (string.Equals(relative, "pack.json", StringComparison.OrdinalIgnoreCase)) continue;
            PackContentRules.EnsureDataOnly(path, relative, message => new PackInstallException(message));
        }
        return manifest;
    }

    private static void CopyDirectory(string source, string destination)
    {
        var sourceInfo = new DirectoryInfo(source);
        if ((sourceInfo.Attributes & FileAttributes.ReparsePoint) != 0) throw new PackInstallException("Symbolic-link directories are not allowed in packs.");
        Directory.CreateDirectory(destination);
        foreach (var directory in sourceInfo.EnumerateDirectories()) CopyDirectory(directory.FullName, Path.Combine(destination, directory.Name));
        foreach (var file in sourceInfo.EnumerateFiles())
        {
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0) throw new PackInstallException("Symbolic-link files are not allowed in packs.");
            file.CopyTo(Path.Combine(destination, file.Name), overwrite: false);
        }
    }

    /// <summary>The installer's pack id rule, shared with the pack builder tool so both always agree.</summary>
    /// An id made only of dots ("." or "..") is refused: the id becomes a folder name under Packs\, and ".." would
    /// point at Ryreap's data folder itself.
    public static bool IsValidPackId(string? id) => !string.IsNullOrWhiteSpace(id) && PackIdPattern.IsMatch(id) && id.Any(character => character != '.');
    /// <summary>The installer's relative-path rule for manifest paths, shared with the pack builder tool.</summary>
    public static bool IsSafePackPath(string? path) => path is not null && IsSafeRelativePath(path);

    private static bool IsSymlink(ZipArchiveEntry entry) => ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000;
    private static bool IsSafeRelativePath(string path) => !string.IsNullOrWhiteSpace(path) && !Path.IsPathRooted(path) && path.Replace('\\', '/').Split('/').All(part => part is not "" and not "." and not "..");
    private static string NormalizeRelative(string path) => path.Replace('\\', '/').TrimStart('/');
    private static string SafePath(string root, string relativePath)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var target = Path.GetFullPath(Path.Combine(fullRoot, relativePath));
        if (!target.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase)) throw new PackInstallException("Pack path escapes its folder.");
        return target;
    }
    private static bool IsWithin(string path, string root)
    {
        var normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record PackInstallResult(PackManifest Manifest, string InstallDirectory);
public class PackInstallException(string message) : Exception(message);
public sealed class PackConflictException(PackManifest manifest, string destination) : PackInstallException($"A pack with id '{manifest.Id}' is already installed at {destination}.")
{
    public PackManifest Manifest { get; } = manifest;
    public string Destination { get; } = destination;
}
