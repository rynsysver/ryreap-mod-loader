using System.ComponentModel;
using System.Diagnostics;

namespace Ryreap.ModLoader.Services;

/// <summary>Outcome of checking a user-chosen path. <see cref="Message"/> is always safe to show in the UI.</summary>
public sealed record PathCheckResult(bool IsValid, bool IsSet, string Message)
{
    public static PathCheckResult NotSet(string message) => new(false, false, message);
    public static PathCheckResult Invalid(string message) => new(false, true, message);
    public static PathCheckResult Valid(string message) => new(true, true, message);
}

/// <summary>Outcome of a launch attempt.</summary>
public sealed record LaunchResult(bool Succeeded, string Message, int? ProcessId = null);

/// <summary>
/// Validates the game folder the user picked. It never searches the disk and never reads inside the folder.
/// </summary>
public interface IGameLocator
{
    PathCheckResult ValidateGameFolder(string? path);
}

/// <summary>Validates the launcher executable the user picked, and starts it.</summary>
public interface IGameLauncher
{
    PathCheckResult ValidateLauncher(string? path);

    /// <summary>
    /// Starts the chosen executable exactly as it is: no arguments, no launch flags, no environment changes.
    /// Success means the process started; the game itself is not monitored.
    /// </summary>
    Task<LaunchResult> LaunchAsync(string launcherPath, CancellationToken cancellationToken = default);
}

/// <summary>Real locator: only checks that the chosen folder exists.</summary>
public sealed class GameLocator : IGameLocator
{
    public PathCheckResult ValidateGameFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return PathCheckResult.NotSet("Game folder isn't set. Choose the folder MeowNet is installed in.");
        if (!PathHelpers.TryGetFullPath(path, out var fullPath)) return PathCheckResult.Invalid("The game folder path isn't a valid path.");
        if (File.Exists(fullPath)) return PathCheckResult.Invalid("The game folder path points to a file. Choose a folder instead.");
        if (!Directory.Exists(fullPath)) return PathCheckResult.Invalid($"Game folder not found: {fullPath}");
        return PathCheckResult.Valid("Game folder found.");
    }
}

/// <summary>Real launcher: only checks that the chosen .exe exists, and starts it unchanged.</summary>
public sealed class GameLauncher : IGameLauncher
{
    public PathCheckResult ValidateLauncher(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return PathCheckResult.NotSet("Launcher isn't set. Choose the MeowNet launcher .exe.");
        if (!PathHelpers.TryGetFullPath(path, out var fullPath)) return PathCheckResult.Invalid("The launcher path isn't a valid path.");
        if (!string.Equals(Path.GetExtension(fullPath), ".exe", StringComparison.OrdinalIgnoreCase))
            return PathCheckResult.Invalid("The launcher must be an .exe file.");
        if (!File.Exists(fullPath)) return PathCheckResult.Invalid($"Launcher not found: {fullPath}");
        return PathCheckResult.Valid("Launcher found.");
    }

    public Task<LaunchResult> LaunchAsync(string launcherPath, CancellationToken cancellationToken = default)
    {
        var check = ValidateLauncher(launcherPath);
        if (!check.IsValid) return Task.FromResult(new LaunchResult(false, check.Message));

        try
        {
            using var process = Process.Start(CreateStartInfo(launcherPath));
            return Task.FromResult(process is null
                ? new LaunchResult(false, "The launcher did not start.")
                : new LaunchResult(true, "Launcher started.", process.Id));
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(new LaunchResult(false, $"Could not start the launcher: {exception.Message}"));
        }
    }

    /// <summary>
    /// How the launcher is started: the chosen .exe, unchanged. No arguments, no flags, and the environment is
    /// not touched (it is never read or set here, so the launcher inherits Ryreap's environment as-is).
    /// The working folder is the launcher's own folder, as when it is double-clicked.
    /// </summary>
    public static ProcessStartInfo CreateStartInfo(string launcherPath)
    {
        var fullPath = Path.GetFullPath(launcherPath);
        return new ProcessStartInfo
        {
            FileName = fullPath,
            WorkingDirectory = Path.GetDirectoryName(fullPath)!,
            UseShellExecute = false
        };
    }
}

internal static class PathHelpers
{
    public static bool TryGetFullPath(string path, out string fullPath)
    {
        fullPath = string.Empty;
        try
        {
            var trimmed = path.Trim().Trim('"');
            if (trimmed.Length == 0 || trimmed.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(trimmed)) return false;
            fullPath = Path.GetFullPath(trimmed);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            return false;
        }
    }
}
