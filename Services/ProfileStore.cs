using System.Text.Json;
using Ryreap.ModLoader.Models;

namespace Ryreap.ModLoader.Services;

public sealed class ProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _path;
    private readonly SemaphoreSlim _saveLock = new(1, 1);

    public ProfileStore(string path) => _path = Path.GetFullPath(path);

    public async Task<ProfileDocument> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path)) return new ProfileDocument();
        await using var stream = File.OpenRead(_path);
        return await JsonSerializer.DeserializeAsync<ProfileDocument>(stream, JsonOptions, cancellationToken)
            ?? new ProfileDocument();
    }

    /// <summary>
    /// Saves are often requested several at once (e.g. every setting saving its default while a pack loads),
    /// so they run one at a time and each writes its own temp file before atomically replacing profiles.json.
    /// </summary>
    public async Task SaveAsync(ProfileDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        // Snapshot synchronously on the caller's thread so later edits can't change the document mid-write.
        var json = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);

        await _saveLock.WaitAsync(cancellationToken);
        var temporaryPath = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            await File.WriteAllBytesAsync(temporaryPath, json, cancellationToken);
            File.Move(temporaryPath, _path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temporaryPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
        finally
        {
            _saveLock.Release();
        }
    }
}
