using System.Text.Json.Serialization;

namespace Ryreap.ModLoader.Models;

public sealed class PackManifest
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Author { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string GameBuild { get; init; } = string.Empty;
    public List<PackFile> Files { get; init; } = [];
    public List<PackSettingDefinition> Settings { get; init; } = [];
    public List<PackSettingDefinition> Keybinds { get; init; } = [];
}

public sealed class PackFile
{
    /// <summary>Path relative to the directory containing pack.json. Forward slashes are recommended.</summary>
    public string Path { get; init; } = string.Empty;
    public string Sha256 { get; init; } = string.Empty;
    public long? SizeBytes { get; init; }
}

public sealed class PackSettingDefinition
{
    public string Id { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PackSettingKind Kind { get; init; }
    public string? Description { get; init; }
    public object? DefaultValue { get; init; }
    public double? Minimum { get; init; }
    public double? Maximum { get; init; }
    public double? Step { get; init; }
    public double? DefaultNumber { get; init; }
    public bool? DefaultBoolean { get; init; }
    public string? DefaultText { get; init; }
    public List<PackSettingOption> Options { get; init; } = [];
}

public enum PackSettingKind { Toggle, Text, Number, Choice, Keybind }

public sealed class PackSettingOption
{
    public string Value { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
}
