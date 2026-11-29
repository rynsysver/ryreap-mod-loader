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
    private byte[]? _lastWrittenJson;

    public ProfileStore(string path) => _path = Path.GetFullPath(path);

    public async Task<ProfileDocument> LoadAsync(CancellationToken cancellationToken = default)
    {
        // Forget what we last wrote until a load fully succeeds, so a missing or corrupt file can never
        // leave stale bytes that would make the next save be skipped.
        _lastWrittenJson = null;
        if (!File.Exists(_path)) return new ProfileDocument();
        var bytes = await File.ReadAllBytesAsync(_path, cancellationToken);
        var document = JsonSerializer.Deserialize<ProfileDocument>(bytes, JsonOptions) ?? new ProfileDocument();
        _lastWrittenJson = bytes;
        return document;
    }

    /// <summary>
    /// Saves are often requested several at once (e.g. every setting saving its default while a pack loads).
    /// They run one at a time; each serializes the document only after taking the lock, so the last save to run
    /// always writes the newest state. A save whose JSON matches what is already on disk is skipped, which
    /// collapses a burst of saves into at most a couple of writes.
    /// </summary>
    public async Task SaveAsync(ProfileDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        // Callers are on the WPF UI thread, and the await resumes there, so serializing below cannot race
        // with UI edits to the document.
        await _saveLock.WaitAsync(cancellationToken);
        string? temporaryPath = null;
        try
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions);
            if (_lastWrittenJson is not null && json.AsSpan().SequenceEqual(_lastWrittenJson) && File.Exists(_path))
                return;

            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            temporaryPath = $"{_path}.{Guid.NewGuid():N}.tmp";
            await File.WriteAllBytesAsync(temporaryPath, json, cancellationToken);
            File.Move(temporaryPath, _path, overwrite: true);
            _lastWrittenJson = json;
        }
        catch
        {
            if (temporaryPath is not null)
                try { File.Delete(temporaryPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
        finally
        {
            _saveLock.Release();
        }
    }
}
