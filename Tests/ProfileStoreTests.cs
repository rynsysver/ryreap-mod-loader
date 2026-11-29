using System.Text.Json;
using Ryreap.ModLoader.Models;
using Ryreap.ModLoader.Services;
using Xunit;

namespace Ryreap.ModLoader.Tests;

public sealed class ProfileStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ryreap-tests-" + Guid.NewGuid().ToString("N"));
    private string ProfilesPath => Path.Combine(_directory, "profiles.json");

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private static ProfileDocument NewDocument(string name)
    {
        var document = new ProfileDocument();
        document.Profiles.Add(new Profile { Name = name });
        return document;
    }

    private string NameOnDisk()
    {
        using var json = JsonDocument.Parse(File.ReadAllBytes(ProfilesPath));
        return json.RootElement.GetProperty("profiles")[0].GetProperty("name").GetString()!;
    }

    private string[] LeftoverTempFiles() => Directory.GetFiles(_directory, "*.tmp");

    [Fact]
    public async Task FailedMove_ThenIdenticalSave_StillWrites()
    {
        var store = new ProfileStore(ProfilesPath);
        var document = NewDocument("A");
        await store.SaveAsync(document);

        document.Profiles[0].Name = "B";
        // Hold profiles.json open without sharing so File.Move cannot replace it.
        using (new FileStream(ProfilesPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var failure = await Record.ExceptionAsync(() => store.SaveAsync(document));
            Assert.True(failure is IOException or UnauthorizedAccessException, $"Expected the move to fail, got {failure?.GetType().Name ?? "no exception"}.");
        }

        Assert.Empty(LeftoverTempFiles());
        Assert.Equal("A", NameOnDisk());

        // Same content as the failed save: it must not be skipped.
        await store.SaveAsync(document);
        Assert.Equal("B", NameOnDisk());
        Assert.Empty(LeftoverTempFiles());
    }

    [Fact]
    public async Task CorruptFileOnLoad_DoesNotLeaveStaleMemory()
    {
        var store = new ProfileStore(ProfilesPath);
        var document = NewDocument("A");
        await store.SaveAsync(document);

        await File.WriteAllTextAsync(ProfilesPath, "{ this is not json");
        await Assert.ThrowsAnyAsync<JsonException>(() => store.LoadAsync());

        // Identical to the last successful write, but the file on disk is corrupt, so it must be rewritten.
        await store.SaveAsync(document);
        Assert.Equal("A", NameOnDisk());
    }

    [Fact]
    public async Task MissingFile_IdenticalSave_StillWrites()
    {
        var store = new ProfileStore(ProfilesPath);
        var document = NewDocument("A");
        await store.SaveAsync(document);

        File.Delete(ProfilesPath);
        await store.SaveAsync(document);

        Assert.Equal("A", NameOnDisk());
    }

    [Fact]
    public async Task Load_RemembersBytesActuallyRead()
    {
        await new ProfileStore(ProfilesPath).SaveAsync(NewDocument("A"));
        var before = File.GetLastWriteTimeUtc(ProfilesPath);

        var store = new ProfileStore(ProfilesPath);
        var loaded = await store.LoadAsync();
        await Task.Delay(50);
        await store.SaveAsync(loaded);

        Assert.Equal(before, File.GetLastWriteTimeUtc(ProfilesPath));
    }

    [Fact]
    public async Task RealChange_IsNeverSkipped()
    {
        var store = new ProfileStore(ProfilesPath);
        var document = NewDocument("A");
        await store.SaveAsync(document);

        document.Profiles[0].Name = "a"; // differs only by case
        await store.SaveAsync(document);

        Assert.Equal("a", NameOnDisk());
    }

    [Fact]
    public async Task OverlappingSaves_LastStateWins_AndNoTempFilesRemain()
    {
        var store = new ProfileStore(ProfilesPath);
        var document = NewDocument("start");
        var saves = new List<Task>();
        for (var i = 0; i < 200; i++)
        {
            document.Profiles[0].Name = $"P{i}";
            saves.Add(store.SaveAsync(document));
        }
        await Task.WhenAll(saves);

        Assert.Equal("P199", NameOnDisk());
        Assert.Empty(LeftoverTempFiles());
    }
}
