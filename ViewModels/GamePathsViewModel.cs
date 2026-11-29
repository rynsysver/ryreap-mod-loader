using Ryreap.ModLoader.Models;
using Ryreap.ModLoader.Services;

namespace Ryreap.ModLoader.ViewModels;

/// <summary>
/// The "Game paths" area: lets the user pick the game folder and launcher, validates them,
/// and enables the Launch button only when both are valid. It does not start the game yet.
/// </summary>
public sealed class GamePathsViewModel : ObservableObject
{
    public const string LaunchNotEnabledMessage = "Game paths look valid. Starting the game isn't enabled yet; that comes in a later update.";

    private readonly AppSettingsStore _store;
    private readonly IGameLocator _locator;
    private readonly IGameLauncher _launcher;
    private readonly IGamePathPicker _picker;
    private readonly Action<string> _reportStatus;
    private AppSettings _settings = new();
    private PathCheckResult _gameCheck;
    private PathCheckResult _launcherCheck;

    public GamePathsViewModel(AppSettingsStore store, IGameLocator locator, IGameLauncher launcher, IGamePathPicker picker, Action<string> reportStatus)
    {
        _store = store;
        _locator = locator;
        _launcher = launcher;
        _picker = picker;
        _reportStatus = reportStatus;
        _gameCheck = _locator.ValidateGameFolder(null);
        _launcherCheck = _launcher.ValidateLauncher(null);

        BrowseGameFolderCommand = new RelayCommand(() => { var path = _picker.PickGameFolder(GamePath); if (path is not null) _ = SetGamePathAsync(path); });
        BrowseLauncherCommand = new RelayCommand(() => { var path = _picker.PickLauncher(LauncherPath); if (path is not null) _ = SetLauncherPathAsync(path); });
        ClearGameFolderCommand = new RelayCommand(() => _ = SetGamePathAsync(string.Empty), () => GamePath.Length > 0);
        ClearLauncherCommand = new RelayCommand(() => _ = SetLauncherPathAsync(string.Empty), () => LauncherPath.Length > 0);
        RecheckCommand = new RelayCommand(Revalidate);
        LaunchCommand = new RelayCommand(Launch, () => CanLaunch);
    }

    public RelayCommand BrowseGameFolderCommand { get; }
    public RelayCommand BrowseLauncherCommand { get; }
    public RelayCommand ClearGameFolderCommand { get; }
    public RelayCommand ClearLauncherCommand { get; }
    public RelayCommand RecheckCommand { get; }
    public RelayCommand LaunchCommand { get; }

    public string GamePath => _settings.GamePath;
    public string LauncherPath => _settings.LauncherPath;
    public string GamePathMessage => _gameCheck.Message;
    public string LauncherPathMessage => _launcherCheck.Message;
    public bool IsGamePathValid => _gameCheck.IsValid;
    public bool IsLauncherPathValid => _launcherCheck.IsValid;
    public bool CanLaunch => IsGamePathValid && IsLauncherPathValid;

    public async Task InitializeAsync()
    {
        _settings = await _store.LoadAsync();
        Revalidate();
        // Create settings.json with empty paths on first start, so the file exists before anything is picked.
        if (!File.Exists(_store.FilePath))
        {
            try { await _store.SaveAsync(_settings); }
            catch (Exception exception) { _reportStatus($"Could not save settings: {exception.Message}"); }
        }
    }

    public Task SetGamePathAsync(string? path) => UpdateAsync(settings => settings.GamePath = (path ?? string.Empty).Trim());
    public Task SetLauncherPathAsync(string? path) => UpdateAsync(settings => settings.LauncherPath = (path ?? string.Empty).Trim());

    /// <summary>Re-checks both paths, e.g. after the user moves or installs the game.</summary>
    public void Revalidate()
    {
        _gameCheck = _locator.ValidateGameFolder(GamePath);
        _launcherCheck = _launcher.ValidateLauncher(LauncherPath);
        foreach (var name in new[] { nameof(GamePath), nameof(LauncherPath), nameof(GamePathMessage), nameof(LauncherPathMessage), nameof(IsGamePathValid), nameof(IsLauncherPathValid), nameof(CanLaunch) })
            OnPropertyChanged(name);
        ClearGameFolderCommand.RaiseCanExecuteChanged();
        ClearLauncherCommand.RaiseCanExecuteChanged();
        LaunchCommand.RaiseCanExecuteChanged();
    }

    private async Task UpdateAsync(Action<AppSettings> change)
    {
        change(_settings);
        Revalidate();
        try { await _store.SaveAsync(_settings); }
        catch (Exception exception) { _reportStatus($"Could not save settings: {exception.Message}"); }
    }

    private void Launch()
    {
        // Re-check right before acting, in case files moved since the last check.
        Revalidate();
        if (!CanLaunch) { _reportStatus("Game paths are not valid. Check the Game paths section."); return; }
        // Deliberately does not call _launcher.LaunchAsync yet: starting the game is a later task.
        _reportStatus(LaunchNotEnabledMessage);
    }
}
