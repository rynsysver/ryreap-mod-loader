using System.Text.Json;
using Ryreap.ModLoader.Models;
using Ryreap.ModLoader.Services;
using Ryreap.ModLoader.Tests.Mocks;
using Ryreap.ModLoader.ViewModels;
using Xunit;

namespace Ryreap.ModLoader.Tests;

public sealed class GameLocatorTests : IDisposable
{
    private readonly FakeGameInstall _game = new();
    private readonly GameLocator _locator = new();
    public void Dispose() => _game.Dispose();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NotSet_IsReportedWithoutThrowing(string? path)
    {
        var result = _locator.ValidateGameFolder(path);
        Assert.False(result.IsValid);
        Assert.False(result.IsSet);
        Assert.Contains("isn't set", result.Message);
    }

    [Fact]
    public void MissingFolder_IsInvalid() => Assert.Contains("not found", _locator.ValidateGameFolder(_game.MissingFolder).Message);

    [Fact]
    public void FileInsteadOfFolder_IsInvalid() => Assert.False(_locator.ValidateGameFolder(_game.LauncherPath).IsValid);

    [Theory]
    [InlineData("relative\\folder")]
    [InlineData("C:\\bad|name")]
    [InlineData("\0")]
    public void BadPaths_AreInvalid_NotExceptions(string path) => Assert.False(_locator.ValidateGameFolder(path).IsValid);

    [Fact]
    public void ExistingFolder_IsValid() => Assert.True(_locator.ValidateGameFolder(_game.GameFolder).IsValid);
}

public sealed class GameLauncherTests : IDisposable
{
    private readonly FakeGameInstall _game = new();
    private readonly GameLauncher _launcher = new();
    public void Dispose() => _game.Dispose();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NotSet_IsReported(string? path) => Assert.False(_launcher.ValidateLauncher(path).IsSet);

    [Fact]
    public void MissingExe_IsInvalid() => Assert.Contains("not found", _launcher.ValidateLauncher(_game.MissingLauncher).Message);

    [Fact]
    public void NonExeFile_IsInvalid()
    {
        var textFile = Path.Combine(_game.GameFolder, "readme.txt");
        File.WriteAllText(textFile, "x");
        Assert.Contains(".exe", _launcher.ValidateLauncher(textFile).Message);
    }

    [Fact]
    public void ExistingExe_IsValid() => Assert.True(_launcher.ValidateLauncher(_game.LauncherPath).IsValid);

    [Fact]
    public async Task Launch_InvalidPath_FailsWithoutThrowing()
    {
        var result = await _launcher.LaunchAsync(_game.MissingLauncher);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Launch_FakeExeThatIsNotAProgram_ReportsFailureWithoutThrowing()
    {
        var result = await _launcher.LaunchAsync(_game.LauncherPath);
        Assert.False(result.Succeeded);
        Assert.Contains("Could not start", result.Message);
    }
}

public sealed class AppSettingsStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ryreap-settings-" + Guid.NewGuid().ToString("N"));
    private string SettingsPath => Path.Combine(_directory, "settings.json");
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }

    [Fact]
    public async Task MissingFile_GivesEmptyDefaults()
    {
        var settings = await new AppSettingsStore(SettingsPath).LoadAsync();
        Assert.Equal(string.Empty, settings.GamePath);
        Assert.Equal(string.Empty, settings.LauncherPath);
    }

    [Fact]
    public async Task CorruptFile_GivesEmptyDefaults_WithoutThrowing()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(SettingsPath, "{ nope");
        var settings = await new AppSettingsStore(SettingsPath).LoadAsync();
        Assert.Equal(string.Empty, settings.GamePath);
    }

    [Fact]
    public async Task NullPathsInFile_BecomeEmpty()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(SettingsPath, "{ \"gamePath\": null, \"launcherPath\": null }");
        var settings = await new AppSettingsStore(SettingsPath).LoadAsync();
        Assert.Equal(string.Empty, settings.GamePath);
        Assert.Equal(string.Empty, settings.LauncherPath);
    }

    [Fact]
    public async Task SaveThenLoad_RoundTrips_AndLeavesNoTempFiles()
    {
        var store = new AppSettingsStore(SettingsPath);
        await store.SaveAsync(new AppSettings { GamePath = @"C:\Games\Fake", LauncherPath = @"C:\Games\Fake\Launcher.exe" });

        var loaded = await new AppSettingsStore(SettingsPath).LoadAsync();
        Assert.Equal(@"C:\Games\Fake", loaded.GamePath);
        Assert.Equal(@"C:\Games\Fake\Launcher.exe", loaded.LauncherPath);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));

        using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(SettingsPath));
        Assert.True(json.RootElement.TryGetProperty("gamePath", out _));
        Assert.True(json.RootElement.TryGetProperty("launcherPath", out _));
    }
}

public sealed class GamePathsViewModelTests : IDisposable
{
    private readonly FakeGameInstall _game = new();
    private readonly string _settingsDirectory = Path.Combine(Path.GetTempPath(), "ryreap-vm-" + Guid.NewGuid().ToString("N"));
    private readonly MockGameLocator _locator = new();
    private readonly MockGameLauncher _launcher = new();
    private readonly MockGamePathPicker _picker = new();
    private readonly List<string> _status = [];

    public void Dispose()
    {
        _game.Dispose();
        if (Directory.Exists(_settingsDirectory)) Directory.Delete(_settingsDirectory, true);
    }

    private AppSettingsStore Store => new(Path.Combine(_settingsDirectory, "settings.json"));

    private async Task<GamePathsViewModel> CreateAsync()
    {
        var viewModel = new GamePathsViewModel(Store, _locator, _launcher, _picker, _status.Add);
        await viewModel.InitializeAsync();
        return viewModel;
    }

    [Fact]
    public async Task NothingSet_LaunchDisabled_ClearMessages()
    {
        var viewModel = await CreateAsync();
        Assert.False(viewModel.CanLaunch);
        Assert.False(viewModel.LaunchCommand.CanExecute(null));
        Assert.Contains("isn't set", viewModel.GamePathMessage);
        Assert.Contains("isn't set", viewModel.LauncherPathMessage);
    }

    [Fact]
    public async Task FirstStart_CreatesSettingsFile_WithEmptyPaths()
    {
        await CreateAsync();
        var path = Path.Combine(_settingsDirectory, "settings.json");
        Assert.True(File.Exists(path));
        using var json = JsonDocument.Parse(await File.ReadAllBytesAsync(path));
        Assert.Equal(string.Empty, json.RootElement.GetProperty("gamePath").GetString());
        Assert.Equal(string.Empty, json.RootElement.GetProperty("launcherPath").GetString());
    }

    [Fact]
    public async Task ValidPaths_EnableLaunch_AndAreSaved()
    {
        var viewModel = await CreateAsync();
        await viewModel.SetGamePathAsync(_game.GameFolder);
        Assert.False(viewModel.CanLaunch); // launcher still missing
        await viewModel.SetLauncherPathAsync(_game.LauncherPath);

        Assert.True(viewModel.CanLaunch);
        Assert.True(viewModel.LaunchCommand.CanExecute(null));

        var saved = await Store.LoadAsync();
        Assert.Equal(_game.GameFolder, saved.GamePath);
        Assert.Equal(_game.LauncherPath, saved.LauncherPath);
    }

    [Fact]
    public async Task SavedPaths_AreRestoredOnStartup()
    {
        await Store.SaveAsync(new AppSettings { GamePath = _game.GameFolder, LauncherPath = _game.LauncherPath });
        var viewModel = await CreateAsync();
        Assert.True(viewModel.CanLaunch);
    }

    [Fact]
    public async Task MissingPaths_ShowMessage_AndKeepLaunchDisabled()
    {
        var viewModel = await CreateAsync();
        await viewModel.SetGamePathAsync(_game.MissingFolder);
        await viewModel.SetLauncherPathAsync(_game.MissingLauncher);
        Assert.False(viewModel.CanLaunch);
        Assert.Contains("not found", viewModel.GamePathMessage);
        Assert.Contains("not found", viewModel.LauncherPathMessage);
    }

    [Fact]
    public async Task PathDeletedAfterChoosing_RecheckDisablesLaunch()
    {
        var viewModel = await CreateAsync();
        await viewModel.SetGamePathAsync(_game.GameFolder);
        await viewModel.SetLauncherPathAsync(_game.LauncherPath);
        File.Delete(_game.LauncherPath);

        viewModel.RecheckCommand.Execute(null);
        Assert.False(viewModel.CanLaunch);
    }

    [Fact]
    public async Task BrowseCancelled_ChangesNothing()
    {
        var viewModel = await CreateAsync();
        _picker.NextGameFolder = null;
        viewModel.BrowseGameFolderCommand.Execute(null);
        Assert.Equal(string.Empty, viewModel.GamePath);
    }

    [Fact]
    public async Task Clear_ResetsPath_AndDisablesLaunch()
    {
        var viewModel = await CreateAsync();
        await viewModel.SetGamePathAsync(_game.GameFolder);
        await viewModel.SetLauncherPathAsync(_game.LauncherPath);
        viewModel.ClearLauncherCommand.Execute(null);
        Assert.Equal(string.Empty, viewModel.LauncherPath);
        Assert.False(viewModel.CanLaunch);
    }

    [Fact]
    public async Task LaunchButton_DoesNotStartTheGameYet()
    {
        var viewModel = await CreateAsync();
        await viewModel.SetGamePathAsync(_game.GameFolder);
        await viewModel.SetLauncherPathAsync(_game.LauncherPath);

        viewModel.LaunchCommand.Execute(null);

        Assert.Empty(_launcher.LaunchRequests);
        Assert.Equal(GamePathsViewModel.LaunchNotEnabledMessage, _status.Last());
    }
}
