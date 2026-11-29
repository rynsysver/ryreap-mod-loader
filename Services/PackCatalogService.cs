using System.Text.Json;
using Ryreap.ModLoader.Models;

namespace Ryreap.ModLoader.Services;

public sealed class PackCatalogService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly string _packsDirectory;

    public PackCatalogService(string packsDirectory) => _packsDirectory = Path.GetFullPath(packsDirectory);

    public async Task<IReadOnlyDictionary<string, CatalogPack>> LoadAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_packsDirectory);
        var result = new Dictionary<string, CatalogPack>(StringComparer.OrdinalIgnoreCase);
        foreach (var manifestPath in Directory.EnumerateFiles(_packsDirectory, "pack.json", SearchOption.AllDirectories))
        {
            try
            {
                await using var stream = File.OpenRead(manifestPath);
                var manifest = await JsonSerializer.DeserializeAsync<PackManifest>(stream, JsonOptions, cancellationToken);
                if (manifest is null || string.IsNullOrWhiteSpace(manifest.Id)) continue;

                var verification = await PackVerifier.VerifyAsync(manifest, Path.GetDirectoryName(manifestPath)!, cancellationToken);
                result[manifest.Id] = new CatalogPack(manifest, verification);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                var fallback = new PackManifest { Id = Path.GetFileName(Path.GetDirectoryName(manifestPath)!) };
                result[fallback.Id] = new CatalogPack(fallback, new PackVerificationResult([
                    new FileVerificationResult("pack.json", false, "Manifest could not be loaded or verified.")
                ]));
            }
        }

        return result;
    }
}

public sealed record CatalogPack(PackManifest Manifest, PackVerificationResult Verification);
