namespace Ryreap.ModLoader.Models;

/// <summary>
/// Ryreap's own settings, stored in %LocalAppData%\Ryreap Mod Loader\settings.json (never in a MeowNet folder).
/// Both paths are chosen by the user; nothing is detected or hardcoded.
/// </summary>
public sealed class AppSettings
{
    public int SchemaVersion { get; init; } = 1;

    /// <summary>The game folder the user picked. Empty until they pick one.</summary>
    public string GamePath { get; set; } = string.Empty;

    /// <summary>The launcher .exe the user picked. Empty until they pick one.</summary>
    public string LauncherPath { get; set; } = string.Empty;

    /// <summary>Pack repository index URLs (https only) the user added. Empty by default: there is no bundled repository.</summary>
    public List<string> PackRepositories { get; set; } = [];
}
