using System.Text.Json;
using Ryreap.ModLoader.Models;

namespace Ryreap.ModLoader.Services;

/// <summary>
/// Copies of Ryreap's own profiles.json, kept in %LocalAppData%\Ryreap Mod Loader\snapshots\.
/// Only ever reads profiles.json and reads/writes files in the snapshots folder. Never touches game or MeowNet files.
/// </summary>
public sealed class ProfileSnapshotService
{
    public const int SnapshotsToKeep = 5;
    public const string KnownGoodFileName = "last-known-good.json";
    private const string SnapshotPrefix = "profiles-";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly string _profilesPath;
    private readonly Func<DateTimeOffset> _clock;

    public ProfileSnapshotService(string profilesPath, string snapshotsDirectory, Func<DateTimeOffset>? clock = null)
    {
        _profilesPath = Path.GetFullPath(profilesPath);
        SnapshotsDirectory = Path.GetFullPath(snapshotsDirectory);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public string SnapshotsDirectory { get; }
    public string KnownGoodPath => Path.Combine(SnapshotsDirectory, KnownGoodFileName);
    public bool HasKnownGood => File.Exists(KnownGoodPath);

    /// <summary>Snapshot files, newest first (not including the known-good copy).</summary>
    public IReadOnlyList<string> ListSnapshots() =>
        Directory.Exists(SnapshotsDirectory)
            ? Directory.GetFiles(SnapshotsDirectory, $"{SnapshotPrefix}*.json").OrderByDescending(Path.GetFileName, StringComparer.Ordinal).ToList()
            : [];

    /// <summary>Copies profiles.json into a new snapshot and prunes to the newest 5. Returns null if there is no profiles.json yet.</summary>
    public async Task<string?> CreateSnapshotAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_profilesPath)) return null;
        var bytes = await File.ReadAllBytesAsync(_profilesPath, cancellationToken);
        Directory.CreateDirectory(SnapshotsDirectory);
        var path = Path.Combine(SnapshotsDirectory, $"{SnapshotPrefix}{_clock():yyyyMMdd-HHmmss-fffffff}.json");
        if (File.Exists(path)) path = Path.Combine(SnapshotsDirectory, $"{SnapshotPrefix}{_clock():yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}.json");
        await WriteAtomicallyAsync(path, bytes, cancellationToken);
        Prune();
        return path;
    }

    /// <summary>Marks a snapshot as the last known good by copying it to last-known-good.json (so pruning can't remove it).</summary>
    public async Task MarkKnownGoodAsync(string snapshotPath, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(snapshotPath);
        if (!IsInsideSnapshots(fullPath)) throw new ArgumentException("Snapshot must be inside Ryreap's snapshots folder.", nameof(snapshotPath));
        var bytes = await File.ReadAllBytesAsync(fullPath, cancellationToken);
        await WriteAtomicallyAsync(KnownGoodPath, bytes, cancellationToken);
    }

    /// <summary>Reads the known-good snapshot. Returns null if there isn't one. Throws <see cref="JsonException"/> if it is corrupt.</summary>
    public async Task<ProfileDocument?> ReadKnownGoodAsync(CancellationToken cancellationToken = default)
    {
        if (!HasKnownGood) return null;
        var bytes = await File.ReadAllBytesAsync(KnownGoodPath, cancellationToken);
        return JsonSerializer.Deserialize<ProfileDocument>(bytes, JsonOptions) ?? throw new JsonException("Known-good snapshot is empty.");
    }

    private bool IsInsideSnapshots(string fullPath) =>
        string.Equals(Path.GetDirectoryName(fullPath), SnapshotsDirectory, StringComparison.OrdinalIgnoreCase);

    private void Prune()
    {
        foreach (var old in ListSnapshots().Skip(SnapshotsToKeep))
            try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static async Task WriteAtomicallyAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(temporaryPath, bytes, cancellationToken);
            File.Move(temporaryPath, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temporaryPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }
}
