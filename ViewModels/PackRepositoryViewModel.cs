using System.Collections.ObjectModel;
using Ryreap.ModLoader.Models;
using Ryreap.ModLoader.Services;

namespace Ryreap.ModLoader.ViewModels;

public sealed class RepositoryPackViewModel(PackRepositoryEntry entry, bool isInstalled)
{
    public PackRepositoryEntry Entry { get; } = entry;
    public string Id => Entry.Id;
    public string Name => Entry.Name;
    public string Version => Entry.Version;
    public string Author => string.IsNullOrWhiteSpace(Entry.Author) ? "Unknown" : Entry.Author;
    public string Description => Entry.Description.Length > 500 ? Entry.Description[..500] + "…" : Entry.Description;
    public bool IsInstalled { get; } = isInstalled;
    public string InstalledText => IsInstalled ? "Installed" : string.Empty;
}

/// <summary>
/// The "Pack repositories" window: add/remove repository URLs, browse one, and install a pack from it.
/// Nothing is fetched unless the user clicks Browse or Install. Installs go through the normal PackInstallService.
/// </summary>
public sealed class PackRepositoryViewModel : ObservableObject
{
    private readonly AppSettingsSession _settings;
    private readonly PackRepositoryClient _client;
    private readonly PackRepositoryInstaller _installer;
    private readonly Func<IReadOnlyCollection<string>> _installedPackIds;
    private readonly Func<PackManifest, bool> _confirmReplace;
    private readonly Func<Task> _onInstalled;
    private string _newRepositoryUrl = string.Empty;
    private string? _selectedRepository;
    private RepositoryPackViewModel? _selectedPack;
    private string _message = "Add a pack repository (an https:// link to its index.json), then click Browse.";
    private string _notes = string.Empty;
    private string _repositoryTitle = string.Empty;
    private bool _isBusy;

    public PackRepositoryViewModel(
        AppSettingsSession settings,
        PackRepositoryClient client,
        PackInstallService installService,
        Func<IReadOnlyCollection<string>> installedPackIds,
        Func<PackManifest, bool> confirmReplace,
        Func<Task> onInstalled,
        string? downloadTempDirectory = null)
    {
        _settings = settings;
        _client = client;
        _installer = new PackRepositoryInstaller(client, installService, downloadTempDirectory);
        _installedPackIds = installedPackIds;
        _confirmReplace = confirmReplace;
        _onInstalled = onInstalled;

        AddRepositoryCommand = new RelayCommand(() => _ = AddRepositoryAsync(NewRepositoryUrl), () => !IsBusy && NewRepositoryUrl.Trim().Length > 0);
        RemoveRepositoryCommand = new RelayCommand(() => _ = RemoveRepositoryAsync(), () => !IsBusy && SelectedRepository is not null);
        BrowseCommand = new RelayCommand(() => _ = BrowseAsync(), () => !IsBusy && SelectedRepository is not null);
        InstallCommand = new RelayCommand(() => _ = InstallSelectedAsync(), () => !IsBusy && SelectedPack is not null);
    }

    public ObservableCollection<string> Repositories { get; } = [];
    public ObservableCollection<RepositoryPackViewModel> Packs { get; } = [];
    public RelayCommand AddRepositoryCommand { get; }
    public RelayCommand RemoveRepositoryCommand { get; }
    public RelayCommand BrowseCommand { get; }
    public RelayCommand InstallCommand { get; }

    public string NewRepositoryUrl { get => _newRepositoryUrl; set { if (SetProperty(ref _newRepositoryUrl, value ?? string.Empty)) RaiseCommands(); } }
    public string? SelectedRepository
    {
        get => _selectedRepository;
        set
        {
            if (!SetProperty(ref _selectedRepository, value)) return;
            Packs.Clear();
            Notes = string.Empty;
            RepositoryTitle = string.Empty;
            RaiseCommands();
        }
    }
    public RepositoryPackViewModel? SelectedPack { get => _selectedPack; set { if (SetProperty(ref _selectedPack, value)) RaiseCommands(); } }
    public string Message { get => _message; private set => SetProperty(ref _message, value); }
    public string Notes { get => _notes; private set => SetProperty(ref _notes, value); }
    public string RepositoryTitle { get => _repositoryTitle; private set => SetProperty(ref _repositoryTitle, value); }
    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) RaiseCommands(); } }

    /// <summary>Loads the saved repository list. Makes no network requests.</summary>
    public async Task InitializeAsync()
    {
        await _settings.LoadAsync();
        Repositories.Clear();
        foreach (var url in _settings.Current.PackRepositories) Repositories.Add(url);
        SelectedRepository = Repositories.FirstOrDefault();
    }

    public async Task AddRepositoryAsync(string url)
    {
        if (PackRepositoryClient.CheckUrl(url, out var uri) is string problem) { Message = problem; return; }
        var normalized = uri!.AbsoluteUri;
        if (Repositories.Any(existing => string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            Message = "That repository is already in the list.";
            SelectedRepository = Repositories.First(existing => string.Equals(existing, normalized, StringComparison.OrdinalIgnoreCase));
            return;
        }

        try
        {
            await _settings.UpdateAsync(settings => settings.PackRepositories.Add(normalized));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Message = $"Could not save settings: {exception.Message}";
            return;
        }
        Repositories.Add(normalized);
        SelectedRepository = normalized;
        NewRepositoryUrl = string.Empty;
        Message = "Repository added. Click Browse to see its packs.";
    }

    public async Task RemoveRepositoryAsync()
    {
        if (SelectedRepository is not { } url) return;
        try
        {
            await _settings.UpdateAsync(settings => settings.PackRepositories.RemoveAll(existing => string.Equals(existing, url, StringComparison.OrdinalIgnoreCase)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Message = $"Could not save settings: {exception.Message}";
            return;
        }
        Repositories.Remove(url);
        SelectedRepository = Repositories.FirstOrDefault();
        Message = "Repository removed.";
    }

    /// <summary>Fetches the selected repository's index.json and lists its packs. Installs nothing.</summary>
    public async Task BrowseAsync()
    {
        if (SelectedRepository is not { } url || IsBusy) return;
        IsBusy = true;
        Packs.Clear();
        Notes = string.Empty;
        Message = "Loading index.json…";
        try
        {
            var index = await _client.FetchIndexAsync(url);
            var installed = new HashSet<string>(_installedPackIds(), StringComparer.OrdinalIgnoreCase);
            foreach (var entry in index.Packs.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
                Packs.Add(new RepositoryPackViewModel(entry, installed.Contains(entry.Id)));
            RepositoryTitle = index.Name ?? index.IndexUri.Host;
            Notes = string.Join(Environment.NewLine, index.Notes);
            Message = Packs.Count == 0 ? "This repository lists no usable packs." : $"{Packs.Count} pack(s) available. Select one and click Install.";
            SelectedPack = Packs.FirstOrDefault();
        }
        catch (PackRepositoryException exception)
        {
            Message = $"Could not load the repository: {exception.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Downloads the selected pack, checks its SHA-256, and installs it through the normal installer.</summary>
    public async Task InstallSelectedAsync()
    {
        if (SelectedPack is not { } pack || IsBusy) return;
        IsBusy = true;
        Message = $"Downloading {pack.Name} {pack.Version}…";
        try
        {
            PackInstallResult result;
            try
            {
                result = await _installer.InstallAsync(pack.Entry, replaceExisting: false);
            }
            catch (PackConflictException conflict)
            {
                if (!_confirmReplace(conflict.Manifest)) { Message = "Install cancelled; the installed pack was kept."; return; }
                Message = $"Replacing with {pack.Name} {pack.Version}…";
                result = await _installer.InstallAsync(pack.Entry, replaceExisting: true);
            }

            Message = $"Installed {result.Manifest.Name} {result.Manifest.Version}. Add it to a profile from the main window.";
            await _onInstalled();
        }
        catch (PackRepositoryException exception)
        {
            Message = $"Not installed: {exception.Message}";
        }
        catch (PackInstallException exception)
        {
            Message = $"Not installed: the pack failed validation. {exception.Message}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Message = $"Not installed: {exception.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void RaiseCommands()
    {
        AddRepositoryCommand.RaiseCanExecuteChanged();
        RemoveRepositoryCommand.RaiseCanExecuteChanged();
        BrowseCommand.RaiseCanExecuteChanged();
        InstallCommand.RaiseCanExecuteChanged();
    }
}
