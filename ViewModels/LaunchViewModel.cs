using System.Text.Json;
using Ryreap.ModLoader.Models;
using Ryreap.ModLoader.Services;

namespace Ryreap.ModLoader.ViewModels;

/// <summary>
/// Launch MeowNet button, the "Did the game start OK?" prompt, and restoring the last working profiles.
/// Starts only the launcher the user chose, unchanged. Rollback only touches Ryreap's own profiles.json and snapshots.
/// </summary>
public sealed class LaunchViewModel : ObservableObject
{
    private readonly GamePathsViewModel _gamePaths;
    private readonly IGameLauncher _launcher;
    private readonly ProfileSnapshotService _snapshots;
    private readonly AppLog _log;
    private readonly Func<Task> _flushProfilesAsync;
    private readonly Func<ProfileDocument, Task> _restoreProfilesAsync;
    private readonly Action<string> _reportStatus;
    private bool _isLaunching;
    private bool _showStartedPrompt;
    private bool _showRestoreOffer;
    private string? _pendingSnapshot;

    public LaunchViewModel(
        GamePathsViewModel gamePaths,
        IGameLauncher launcher,
        ProfileSnapshotService snapshots,
        AppLog log,
        Func<Task> flushProfilesAsync,
        Func<ProfileDocument, Task> restoreProfilesAsync,
        Action<string> reportStatus)
    {
        _gamePaths = gamePaths;
        _launcher = launcher;
        _snapshots = snapshots;
        _log = log;
        _flushProfilesAsync = flushProfilesAsync;
        _restoreProfilesAsync = restoreProfilesAsync;
        _reportStatus = reportStatus;

        LaunchCommand = new RelayCommand(() => _ = LaunchAsync(), () => CanLaunch);
        GameStartedYesCommand = new RelayCommand(() => _ = AnswerYesAsync());
        GameStartedNoCommand = new RelayCommand(AnswerNo);
        RestoreCommand = new RelayCommand(() => _ = RestoreAsync());
        DismissCommand = new RelayCommand(() => { ShowStartedPrompt = false; ShowRestoreOffer = false; });

        _gamePaths.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GamePathsViewModel.CanLaunch)) RaiseLaunchState();
        };
    }

    public RelayCommand LaunchCommand { get; }
    public RelayCommand GameStartedYesCommand { get; }
    public RelayCommand GameStartedNoCommand { get; }
    public RelayCommand RestoreCommand { get; }
    public RelayCommand DismissCommand { get; }

    public bool CanLaunch => _gamePaths.CanLaunch && !_isLaunching;
    public bool ShowStartedPrompt { get => _showStartedPrompt; private set => SetProperty(ref _showStartedPrompt, value); }
    public bool ShowRestoreOffer { get => _showRestoreOffer; private set => SetProperty(ref _showRestoreOffer, value); }
    /// <summary>The snapshot taken before the most recent successful launch, waiting for a Yes/No answer.</summary>
    public string? PendingSnapshot => _pendingSnapshot;

    public async Task LaunchAsync()
    {
        if (_isLaunching) return;
        _gamePaths.Revalidate();
        if (!_gamePaths.CanLaunch)
        {
            _log.Warn("Launch blocked: game paths are not valid.");
            _reportStatus("Game paths are not valid. Check the Game paths section.");
            return;
        }

        SetLaunching(true);
        ShowStartedPrompt = false;
        ShowRestoreOffer = false;
        _pendingSnapshot = null;
        var launcherPath = _gamePaths.LauncherPath;
        try
        {
            string? snapshot = null;
            try
            {
                await _flushProfilesAsync();
                snapshot = await _snapshots.CreateSnapshotAsync();
                _log.Info(snapshot is null
                    ? "No profiles.json yet, so no snapshot was taken."
                    : $"Snapshot saved before launch: {Path.GetFileName(snapshot)}");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _log.Warn($"Could not save a snapshot before launch: {exception.Message}");
            }

            _log.Info($"Launch attempt. Launcher: \"{launcherPath}\". Game folder: \"{_gamePaths.GamePath}\". No arguments.");
            LaunchResult result;
            try
            {
                result = await _launcher.LaunchAsync(launcherPath);
            }
            catch (Exception exception)
            {
                result = new LaunchResult(false, $"Could not start the launcher: {exception.Message}");
            }

            if (result.Succeeded)
            {
                _log.Info(result.ProcessId is int id ? $"Launcher started (process {id})." : "Launcher started.");
                _pendingSnapshot = snapshot;
                ShowStartedPrompt = true;
                _reportStatus("Launcher started. Did the game start OK?");
            }
            else
            {
                _log.Error($"Launch failed: {result.Message}");
                _reportStatus(result.Message);
            }
        }
        finally
        {
            SetLaunching(false);
        }
    }

    public async Task AnswerYesAsync()
    {
        ShowStartedPrompt = false;
        var snapshot = _pendingSnapshot;
        _pendingSnapshot = null;
        if (snapshot is null || !File.Exists(snapshot))
        {
            _log.Warn("Game reported OK, but there was no snapshot to mark as known good.");
            _reportStatus("Glad it worked. No snapshot was saved for this launch, so nothing was marked as known good.");
            return;
        }

        try
        {
            await _snapshots.MarkKnownGoodAsync(snapshot);
            _log.Info($"Game reported OK. Marked {Path.GetFileName(snapshot)} as last known good.");
            _reportStatus("Saved these profiles as the last working setup.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _log.Error($"Could not mark the snapshot as known good: {exception.Message}");
            _reportStatus($"Could not save the last working setup: {exception.Message}");
        }
    }

    public void AnswerNo()
    {
        ShowStartedPrompt = false;
        _pendingSnapshot = null;
        _log.Info("Game reported NOT OK.");
        if (_snapshots.HasKnownGood)
        {
            ShowRestoreOffer = true;
            _reportStatus("Sorry about that. You can restore the last working profiles.");
        }
        else
        {
            _log.Info("No last-known-good snapshot exists, so restore was not offered.");
            _reportStatus("There is no last working profile snapshot yet, so there is nothing to restore.");
        }
    }

    public async Task RestoreAsync()
    {
        ShowRestoreOffer = false;
        try
        {
            var document = await _snapshots.ReadKnownGoodAsync();
            if (document is null)
            {
                _log.Warn("Restore requested, but there is no last-known-good snapshot.");
                _reportStatus("There is no last working profile snapshot yet, so there is nothing to restore.");
                return;
            }

            await _restoreProfilesAsync(document);
            _log.Info($"Restored profiles.json from {ProfileSnapshotService.KnownGoodFileName}.");
            _reportStatus("Restored the last working profiles.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _log.Error($"Restore failed: {exception.Message}");
            _reportStatus($"Could not restore the last working profiles: {exception.Message}");
        }
    }

    private void SetLaunching(bool value)
    {
        _isLaunching = value;
        RaiseLaunchState();
    }

    private void RaiseLaunchState()
    {
        OnPropertyChanged(nameof(CanLaunch));
        LaunchCommand.RaiseCanExecuteChanged();
    }
}
