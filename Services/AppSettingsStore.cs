using System.Text.Json;
using Ryreap.ModLoader.Models;

namespace Ryreap.ModLoader.Services;

/// <summary>Loads and saves settings.json in Ryreap's own data folder.</summary>
public sealed class AppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly SemaphoreSlim _saveLock = new(1, 1);

    public AppSettingsStore(string path) => FilePath = Path.GetFullPath(path);

    public string FilePath { get; }

    /// <summary>Returns the saved settings, or empty defaults if the file is missing or unreadable. Never throws for bad files.</summary>
    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (!File.Exists(FilePath)) return new AppSettings();
            var bytes = await File.ReadAllBytesAsync(FilePath, cancellationToken);
            var settings = JsonSerializer.Deserialize<AppSettings>(bytes, JsonOptions) ?? new AppSettings();
            settings.GamePath ??= string.Empty;
            settings.LauncherPath ??= string.Empty;
            return settings;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppSettings();
        }
    }

    /// <summary>Saves atomically: one save at a time, each through its own temp file, then a move over settings.json.</summary>
    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await _saveLock.WaitAsync(cancellationToken);
        string? temporaryPath = null;
        try
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(settings, JsonOptions);
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            temporaryPath = $"{FilePath}.{Guid.NewGuid():N}.tmp";
            await File.WriteAllBytesAsync(temporaryPath, json, cancellationToken);
            File.Move(temporaryPath, FilePath, overwrite: true);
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
