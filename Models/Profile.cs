namespace Ryreap.ModLoader.Models;

public sealed class Profile
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; set; } = "New profile";
    public string GameBuild { get; set; } = string.Empty;
    public List<EnabledPack> Packs { get; set; } = [];
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class EnabledPack
{
    public string PackId { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public Dictionary<string, string> Settings { get; set; } = new(StringComparer.Ordinal);
}

public sealed class ProfileDocument
{
    public int SchemaVersion { get; init; } = 1;
    public Guid? ActiveProfileId { get; set; }
    public List<Profile> Profiles { get; set; } = [];
}
