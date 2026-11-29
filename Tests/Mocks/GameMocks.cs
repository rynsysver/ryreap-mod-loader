using Ryreap.ModLoader.Services;

namespace Ryreap.ModLoader.Tests.Mocks;

/// <summary>
/// A stand-in game install for tests: a temporary folder with a fake launcher .exe.
/// The .exe is a few bytes of text, not a real program; nothing related to MeowNet is used.
/// </summary>
public sealed class FakeGameInstall : IDisposable
{
    public FakeGameInstall()
    {
        GameFolder = Path.Combine(Path.GetTempPath(), "ryreap-fake-game-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(GameFolder);
        LauncherPath = Path.Combine(GameFolder, "FakeLauncher.exe");
        File.WriteAllText(LauncherPath, "not a real program");
    }

    public string GameFolder { get; }
    public string LauncherPath { get; }
    public string MissingFolder => Path.Combine(GameFolder, "does-not-exist");
    public string MissingLauncher => Path.Combine(GameFolder, "Missing.exe");

    public void Dispose()
    {
        if (Directory.Exists(GameFolder)) Directory.Delete(GameFolder, recursive: true);
    }
}

/// <summary>Mock locator: delegates to the real checks (which only test existence) and counts calls.</summary>
public sealed class MockGameLocator : IGameLocator
{
    private readonly GameLocator _real = new();
    public int ValidateCalls { get; private set; }

    public PathCheckResult ValidateGameFolder(string? path)
    {
        ValidateCalls++;
        return _real.ValidateGameFolder(path);
    }
}

/// <summary>Mock launcher: real validation, but LaunchAsync never starts a process; it records the call.</summary>
public sealed class MockGameLauncher : IGameLauncher
{
    private readonly GameLauncher _real = new();
    public List<string> LaunchRequests { get; } = [];
    public LaunchResult NextResult { get; set; } = new(true, "Mock launch succeeded.", 1234);
    /// <summary>If set, LaunchAsync throws this instead of returning.</summary>
    public Exception? ThrowOnLaunch { get; set; }
    /// <summary>Runs at the moment of launch, e.g. to check that a snapshot already exists.</summary>
    public Action? OnLaunch { get; set; }

    public PathCheckResult ValidateLauncher(string? path) => _real.ValidateLauncher(path);

    public Task<LaunchResult> LaunchAsync(string launcherPath, CancellationToken cancellationToken = default)
    {
        LaunchRequests.Add(launcherPath);
        OnLaunch?.Invoke();
        if (ThrowOnLaunch is not null) throw ThrowOnLaunch;
        return Task.FromResult(NextResult);
    }
}

/// <summary>Picker that returns preset answers instead of showing dialogs.</summary>
public sealed class MockGamePathPicker : IGamePathPicker
{
    public string? NextGameFolder { get; set; }
    public string? NextLauncher { get; set; }
    public string? PickGameFolder(string? currentPath) => NextGameFolder;
    public string? PickLauncher(string? currentPath) => NextLauncher;
}
