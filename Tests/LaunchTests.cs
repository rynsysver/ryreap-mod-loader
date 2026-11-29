using System.Text.Json;
using System.Text.RegularExpressions;
using Ryreap.ModLoader.Models;
using Ryreap.ModLoader.Services;
using Ryreap.ModLoader.Tests.Mocks;
using Ryreap.ModLoader.ViewModels;
using Xunit;

namespace Ryreap.ModLoader.Tests;

/// <summary>
/// Launch + rollback tests. Everything runs against a fake game folder and a temporary Ryreap data folder;
/// no real game or launcher is involved, and the mock launcher never starts a process.
/// </summary>
public sealed class LaunchTests : IDisposable
{
    private const string FakeSecret = "FAKE-SECRET-TOKEN-0123456789";
    private readonly FakeGameInstall _game = new();
    private readonly string _dataDirectory = Path.Combine(Path.GetTempPath(), "ryreap-launch-" + Guid.NewGuid().ToString("N"));
    private readonly MockGameLauncher _launcher = new();
    private readonly List<string> _status = [];
    private readonly List<ProfileDocument> _reloads = [];
    private readonly ProfileStore _profileStore;
    private readonly ProfileSnapshotService _snapshots;
    private readonly AppLog _log;
    private ProfileDocument _document = new();

    public LaunchTests()
    {
        // Files in the fake game folder that must never end up in logs or be changed.
        File.WriteAllText(Path.Combine(_game.GameFolder, "launch.token"), FakeSecret);
        File.WriteAllText(Path.Combine(_game.GameFolder, "client.cache"), FakeSecret);

        _profileStore = new ProfileStore(Path.Combine(_dataDirectory, "profiles.json"));
        _snapshots = new ProfileSnapshotService(Path.Combine(_dataDirectory, "profiles.json"), Path.Combine(_dataDirectory, "snapshots"));
        _log = new AppLog(Path.Combine(_dataDirectory, "logs"));
    }

    public void Dispose()
    {
        _game.Dispose();
        if (Directory.Exists(_dataDirectory)) Directory.Delete(_dataDirectory, true);
    }

    private async Task<LaunchViewModel> CreateAsync(string profileName = "Default", bool validPaths = true)
    {
        _document = new ProfileDocument();
        _document.Profiles.Add(new Profile { Name = profileName });
        await _profileStore.SaveAsync(_document);

        var gamePaths = new GamePathsViewModel(new AppSettingsStore(Path.Combine(_dataDirectory, "settings.json")),
            new MockGameLocator(), _launcher, new MockGamePathPicker(), _status.Add);
        await gamePaths.InitializeAsync();
        if (validPaths)
        {
            await gamePaths.SetGamePathAsync(_game.GameFolder);
            await gamePaths.SetLauncherPathAsync(_game.LauncherPath);
        }

        return new LaunchViewModel(gamePaths, _launcher, _snapshots, _log,
            flushProfilesAsync: () => _profileStore.SaveAsync(_document),
            restoreProfilesAsync: async restored =>
            {
                await _profileStore.SaveAsync(restored);
                _document = restored;
                _reloads.Add(restored);
            },
            reportStatus: _status.Add);
    }

    private async Task RenameProfileAsync(string name)
    {
        _document.Profiles[0].Name = name;
        await _profileStore.SaveAsync(_document);
    }

    private string ProfileNameOnDisk()
    {
        using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_dataDirectory, "profiles.json")));
        return json.RootElement.GetProperty("profiles")[0].GetProperty("name").GetString()!;
    }

    private string AllLogText() =>
        string.Join("\n", Directory.GetFiles(Path.Combine(_dataDirectory, "logs"), "*.log").Select(File.ReadAllText));

    // ---- Launch ----

    [Fact]
    public async Task LaunchSuccess_StartsOnlyTheChosenLauncher_AndAsksIfGameStarted()
    {
        var launch = await CreateAsync();
        Assert.True(launch.LaunchCommand.CanExecute(null));

        await launch.LaunchAsync();

        Assert.Equal(_game.LauncherPath, Assert.Single(_launcher.LaunchRequests));
        Assert.True(launch.ShowStartedPrompt);
        Assert.Contains("Did the game start OK?", _status.Last());
        Assert.Contains("Launcher started", AllLogText());
        Assert.True(launch.CanLaunch); // button is usable again afterwards
    }

    [Fact]
    public async Task LaunchDisabled_WhenPathsNotSet_AndNothingStarts()
    {
        var launch = await CreateAsync(validPaths: false);
        Assert.False(launch.LaunchCommand.CanExecute(null));

        await launch.LaunchAsync();

        Assert.Empty(_launcher.LaunchRequests);
        Assert.False(launch.ShowStartedPrompt);
    }

    [Fact]
    public async Task LauncherDeletedAfterChoosing_ShowsMessage_NothingStarts_NoCrash()
    {
        var launch = await CreateAsync();
        File.Delete(_game.LauncherPath);

        await launch.LaunchAsync();

        Assert.Empty(_launcher.LaunchRequests);
        Assert.False(launch.ShowStartedPrompt);
        Assert.Contains("not valid", _status.Last());
    }

    [Fact]
    public async Task LauncherReportsFailure_ShowsMessage_NoPrompt()
    {
        var launch = await CreateAsync();
        _launcher.NextResult = new LaunchResult(false, "Could not start the launcher: Access is denied.");

        await launch.LaunchAsync();

        Assert.False(launch.ShowStartedPrompt);
        Assert.Equal("Could not start the launcher: Access is denied.", _status.Last());
        Assert.Contains("Launch failed", AllLogText());
    }

    [Fact]
    public async Task LauncherThrows_ShowsMessage_NoPrompt_NoCrash()
    {
        var launch = await CreateAsync();
        _launcher.ThrowOnLaunch = new InvalidOperationException("boom");

        var exception = await Record.ExceptionAsync(launch.LaunchAsync);

        Assert.Null(exception);
        Assert.False(launch.ShowStartedPrompt);
        Assert.Contains("Could not start the launcher: boom", _status.Last());
        Assert.True(launch.CanLaunch);
    }

    [Fact]
    public void RealLauncher_StartsExeUnchanged_NoArgumentsNoShell()
    {
        var startInfo = GameLauncher.CreateStartInfo(_game.LauncherPath);

        Assert.Equal(Path.GetFullPath(_game.LauncherPath), startInfo.FileName);
        Assert.Equal(string.Empty, startInfo.Arguments);
        Assert.Empty(startInfo.ArgumentList);
        Assert.False(startInfo.UseShellExecute);
        Assert.Equal(_game.GameFolder, startInfo.WorkingDirectory);
    }

    // ---- Snapshots ----

    [Fact]
    public async Task SnapshotOfProfiles_IsSavedBeforeTheLauncherStarts()
    {
        var launch = await CreateAsync("Before launch");
        var snapshotsAtLaunch = -1;
        _launcher.OnLaunch = () => snapshotsAtLaunch = _snapshots.ListSnapshots().Count;

        await launch.LaunchAsync();

        Assert.Equal(1, snapshotsAtLaunch);
        var snapshot = Assert.Single(_snapshots.ListSnapshots());
        Assert.Equal(File.ReadAllBytes(Path.Combine(_dataDirectory, "profiles.json")), File.ReadAllBytes(snapshot));
    }

    [Fact]
    public async Task Snapshots_ArePrunedToNewestFive_KnownGoodSurvives()
    {
        var launch = await CreateAsync("Run 0");
        await launch.LaunchAsync();
        await launch.AnswerYesAsync();
        var knownGood = File.ReadAllBytes(_snapshots.KnownGoodPath);

        for (var run = 1; run <= 6; run++)
        {
            await RenameProfileAsync($"Run {run}");
            await launch.LaunchAsync();
        }

        var remaining = _snapshots.ListSnapshots();
        Assert.Equal(5, remaining.Count);
        var names = remaining.Select(path => JsonDocument.Parse(File.ReadAllBytes(path)).RootElement.GetProperty("profiles")[0].GetProperty("name").GetString()).ToList();
        Assert.Equal(["Run 6", "Run 5", "Run 4", "Run 3", "Run 2"], names);
        Assert.Equal(knownGood, File.ReadAllBytes(_snapshots.KnownGoodPath));
    }

    // ---- Yes / No / Restore ----

    [Fact]
    public async Task Yes_MarksThatLaunchSnapshotAsKnownGood()
    {
        var launch = await CreateAsync("Good");
        await launch.LaunchAsync();
        var snapshot = launch.PendingSnapshot!;

        await launch.AnswerYesAsync();

        Assert.False(launch.ShowStartedPrompt);
        Assert.Equal(File.ReadAllBytes(snapshot), File.ReadAllBytes(_snapshots.KnownGoodPath));
        Assert.Contains("last known good", AllLogText());
    }

    [Fact]
    public async Task No_RestoresTheKnownGoodSnapshot_NotTheLatestOne_AndReloads()
    {
        var launch = await CreateAsync("Good");
        await launch.LaunchAsync();
        await launch.AnswerYesAsync();

        await RenameProfileAsync("Bad");
        await launch.LaunchAsync();
        launch.AnswerNo();
        Assert.True(launch.ShowRestoreOffer);

        await launch.RestoreAsync();

        Assert.False(launch.ShowRestoreOffer);
        Assert.Equal("Good", ProfileNameOnDisk());
        Assert.Equal("Good", Assert.Single(_reloads).Profiles[0].Name);
        Assert.Equal("Restored the last working profiles.", _status.Last());
        Assert.Contains("Restored profiles.json", AllLogText());
    }

    [Fact]
    public async Task No_WithoutKnownGood_SaysSo_AndRestoresNothing()
    {
        var launch = await CreateAsync("Only");
        await launch.LaunchAsync();

        launch.AnswerNo();

        Assert.False(launch.ShowRestoreOffer);
        Assert.Contains("nothing to restore", _status.Last());

        await launch.RestoreAsync(); // even if called directly
        Assert.Empty(_reloads);
        Assert.Equal("Only", ProfileNameOnDisk());
    }

    [Fact]
    public async Task CorruptKnownGood_RestoreReportsError_NoCrash_ProfilesUnchanged()
    {
        var launch = await CreateAsync("Current");
        Directory.CreateDirectory(_snapshots.SnapshotsDirectory);
        await File.WriteAllTextAsync(_snapshots.KnownGoodPath, "{ broken");

        var exception = await Record.ExceptionAsync(launch.RestoreAsync);

        Assert.Null(exception);
        Assert.Empty(_reloads);
        Assert.Equal("Current", ProfileNameOnDisk());
        Assert.Contains("Could not restore", _status.Last());
    }

    // ---- Logging and safety ----

    [Fact]
    public async Task Log_HasTimestampedLines_ChosenPaths_AndNothingFromGameFolderFiles()
    {
        var launch = await CreateAsync("Good");
        await launch.LaunchAsync();
        await launch.AnswerYesAsync();
        await launch.LaunchAsync();
        launch.AnswerNo();
        await launch.RestoreAsync();

        var text = AllLogText();
        Assert.DoesNotContain(FakeSecret, text);
        Assert.DoesNotContain("not a real program", text); // contents of the fake .exe
        Assert.Contains(_game.LauncherPath, text);
        Assert.Contains(_game.GameFolder, text);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            Assert.Matches(new Regex(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} [+-]\d{2}:\d{2} \[(INFO|WARN|ERROR)\] "), line);
    }

    [Fact]
    public async Task GameFolder_IsNeverChanged_ByLaunchOrRollback()
    {
        var before = Directory.GetFiles(_game.GameFolder).ToDictionary(path => Path.GetFileName(path), File.ReadAllText);
        var launch = await CreateAsync("Good");
        await launch.LaunchAsync();
        await launch.AnswerYesAsync();
        await launch.LaunchAsync();
        launch.AnswerNo();
        await launch.RestoreAsync();

        var after = Directory.GetFiles(_game.GameFolder).ToDictionary(path => Path.GetFileName(path), File.ReadAllText);
        Assert.Equal(before, after);
    }

    [Fact]
    public void Logs_ArePrunedToNewestFive()
    {
        var logs = Path.Combine(_dataDirectory, "logs");
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        for (var session = 0; session < 7; session++)
        {
            var time = start.AddMinutes(session);
            new AppLog(logs, () => time).Info($"session {session}");
        }

        var files = Directory.GetFiles(logs, "*.log");
        Assert.Equal(5, files.Length);
        Assert.DoesNotContain(files, file => File.ReadAllText(file).Contains("session 0") || File.ReadAllText(file).Contains("session 1"));
    }

    [Fact]
    public void Log_NewlinesInMessages_CannotFakeExtraLines()
    {
        var log = new AppLog(Path.Combine(_dataDirectory, "logs"));
        log.Info("first\n2026-01-01 00:00:00.000 +00:00 [INFO] fake line");
        Assert.Single(File.ReadAllLines(log.CurrentFile!));
    }
}
