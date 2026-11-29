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

    public ProfileStore(string path) => _path = Path.GetFullPath(path);

    public async Task<ProfileDocument> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path)) return new ProfileDocument();
        await using var stream = File.OpenRead(_path);
        return await JsonSerializer.DeserializeAsync<ProfileDocument>(stream, JsonOptions, cancellationToken)
            ?? new ProfileDocument();
    }

    public async Task SaveAsync(ProfileDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporaryPath = _path + ".tmp";
        await using (var stream = File.Create(temporaryPath))
            await JsonSerializer.SerializeAsync(stream, document, JsonOptions, cancellationToken);

        File.Move(temporaryPath, _path, overwrite: true);
    }
}
