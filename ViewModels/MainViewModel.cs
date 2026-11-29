using System.Collections.ObjectModel;
using Ryreap.ModLoader.Models;
using Ryreap.ModLoader.Services;

namespace Ryreap.ModLoader.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    public const string TargetGameBuild = "15313450";
    private readonly ProfileStore _profileStore;
    private readonly PackCatalogService _packCatalog;
    private readonly PackInstallService _packInstaller;
    private readonly PackSourcePicker _packSourcePicker = new();
    private ProfileDocument _document = new();
    private IReadOnlyDictionary<string, CatalogPack> _catalog = new Dictionary<string, CatalogPack>();
    private ProfileViewModel? _selectedProfile;
    private PackViewModel? _selectedPack;
    private string _profileNameEdit = string.Empty;
    private string _statusMessage = "Loading local profiles…";

    public MainViewModel()
    {
        var dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ryreap Mod Loader");
        _profileStore = new ProfileStore(Path.Combine(dataDirectory, "profiles.json"));
        PacksDirectory = Path.Combine(dataDirectory, "Packs");
        _packCatalog = new PackCatalogService(PacksDirectory);
        _packInstaller = new PackInstallService(PacksDirectory);
        var launcher = new GameLauncher();
        // One shared settings.json for game paths and pack repositories, so neither overwrites the other.
        var settings = new AppSettingsSession(new AppSettingsStore(Path.Combine(dataDirectory, "settings.json")));
        GamePaths = new GamePathsViewModel(
            settings,
            new GameLocator(), launcher, new GamePathPicker(),
            message => StatusMessage = message);
        PackRepositories = new PackRepositoryViewModel(
            settings, new PackRepositoryClient(), _packInstaller,
            installedPackIds: () => _catalog.Keys.ToList(),
            confirmReplace: manifest => System.Windows.MessageBox.Show(
                $"{manifest.Name} is already installed. Replace it with version {manifest.Version} from the repository?",
                "Replace installed pack?", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning) == System.Windows.MessageBoxResult.Yes,
            onInstalled: RefreshAsync);
        Launch = new LaunchViewModel(
            GamePaths, launcher,
            new ProfileSnapshotService(Path.Combine(dataDirectory, "profiles.json"), Path.Combine(dataDirectory, "snapshots")),
            new AppLog(Path.Combine(dataDirectory, "logs")),
            flushProfilesAsync: () => _profileStore.SaveAsync(_document),
            restoreProfilesAsync: ApplyRestoredProfilesAsync,
            reportStatus: message => StatusMessage = message);

        CreateProfileCommand = new RelayCommand(CreateProfile);
        RenameProfileCommand = new RelayCommand(RenameProfile, () => SelectedProfile is not null && !string.IsNullOrWhiteSpace(ProfileNameEdit));
        DuplicateProfileCommand = new RelayCommand(DuplicateProfile, () => SelectedProfile is not null);
        DeleteProfileCommand = new RelayCommand(DeleteProfile, () => SelectedProfile is not null && Profiles.Count > 1);
        SetActiveProfileCommand = new RelayCommand(SetActiveProfile, () => SelectedProfile is not null);
        MovePackUpCommand = new RelayCommand(MovePackUp, () => SelectedPack is not null && Packs.IndexOf(SelectedPack) > 0);
        MovePackDownCommand = new RelayCommand(MovePackDown, () => SelectedPack is not null && Packs.IndexOf(SelectedPack) >= 0 && Packs.IndexOf(SelectedPack) < Packs.Count - 1);
        InstallPackCommand = new RelayCommand(() => _ = InstallPackAsync());
        RefreshCommand = new RelayCommand(() => _ = RefreshAsync());
        OpenPacksFolderCommand = new RelayCommand(OpenPacksFolder);
        AddToProfileCommand = new RelayCommand(AddToProfile, () => SelectedProfile is not null && SelectedInstalledPack is not null && !SelectedProfile.Model.Packs.Any(pack => pack.PackId == SelectedInstalledPack.Id));
        RemoveFromProfileCommand = new RelayCommand(RemoveFromProfile, () => SelectedProfile is not null && SelectedPack is not null);
    }

    public ObservableCollection<ProfileViewModel> Profiles { get; } = [];
    public ObservableCollection<PackViewModel> Packs { get; } = [];
    public ObservableCollection<InstalledPackViewModel> InstalledPacks { get; } = [];
    public RelayCommand CreateProfileCommand { get; }
    public RelayCommand RenameProfileCommand { get; }
    public RelayCommand DuplicateProfileCommand { get; }
    public RelayCommand DeleteProfileCommand { get; }
    public RelayCommand SetActiveProfileCommand { get; }
    public RelayCommand MovePackUpCommand { get; }
    public RelayCommand MovePackDownCommand { get; }
    public RelayCommand InstallPackCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand OpenPacksFolderCommand { get; }
    public RelayCommand AddToProfileCommand { get; }
    public RelayCommand RemoveFromProfileCommand { get; }
    public string PacksDirectory { get; }
    public GamePathsViewModel GamePaths { get; }
    public LaunchViewModel Launch { get; }
    public PackRepositoryViewModel PackRepositories { get; }

    public ProfileViewModel? SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!SetProperty(ref _selectedProfile, value)) return;
            ProfileNameEdit = value?.Name ?? string.Empty;
            RefreshPacks();
            UpdateCommandState();
        }
    }

    public PackViewModel? SelectedPack
    {
        get => _selectedPack;
        set
        {
            if (!SetProperty(ref _selectedPack, value)) return;
            // Another pack's keybinds may have changed since this one was built.
            value?.RefreshKeybindConflicts();
            UpdateCommandState();
        }
    }

    private InstalledPackViewModel? _selectedInstalledPack;
    public InstalledPackViewModel? SelectedInstalledPack
    {
        get => _selectedInstalledPack;
        set
        {
            if (!SetProperty(ref _selectedInstalledPack, value)) return;
            AddToProfileCommand.RaiseCanExecuteChanged();
        }
    }

    public string ProfileNameEdit
    {
        get => _profileNameEdit;
        set
        {
            if (!SetProperty(ref _profileNameEdit, value)) return;
            RenameProfileCommand.RaiseCanExecuteChanged();
        }
    }

    public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }
    public bool HasSelectedPack => SelectedPack is not null;

    public async Task InitializeAsync()
    {
        try
        {
            _document = await _profileStore.LoadAsync();
            if (_document.Profiles.Count == 0)
            {
                var profile = new Profile { Name = "Default", GameBuild = TargetGameBuild };
                _document.Profiles.Add(profile);
                _document.ActiveProfileId = profile.Id;
                await _profileStore.SaveAsync(_document);
            }

            await GamePaths.InitializeAsync();
            await RefreshCatalogAsync();
            if (MakeExistingProfileNamesUnique()) await _profileStore.SaveAsync(_document);
            ShowDocumentInUi();
            StatusMessage = _catalog.Count == 0 ? "No local packs found. Install a validated pack to begin." : "Profiles and local packs loaded.";
        }
        catch (Exception exception)
        {
            StatusMessage = $"Could not load local Ryreap data: {exception.Message}";
        }
    }

    private void ShowDocumentInUi()
    {
        Profiles.Clear();
        foreach (var profile in _document.Profiles) Profiles.Add(new ProfileViewModel(profile));
        _selectedProfile = null; // force the setter below to rebuild the pack list even if the same profile is selected
        SelectedProfile = Profiles.FirstOrDefault(profile => profile.Id == _document.ActiveProfileId) ?? Profiles.FirstOrDefault();
    }

    /// <summary>
    /// Rollback: saves the restored document through ProfileStore (atomic, same save rules) and reloads the UI.
    /// Only Ryreap's own profiles.json is written.
    /// </summary>
    private async Task ApplyRestoredProfilesAsync(ProfileDocument restored)
    {
        if (restored.Profiles.Count == 0)
        {
            var profile = new Profile { Name = "Default", GameBuild = TargetGameBuild };
            restored.Profiles.Add(profile);
            restored.ActiveProfileId = profile.Id;
        }
        _document = restored;
        MakeExistingProfileNamesUnique();
        await _profileStore.SaveAsync(_document);
        ShowDocumentInUi();
    }

    private void CreateProfile()
    {
        var profile = new Profile { Name = CreateUniqueName($"Profile {Profiles.Count + 1}"), GameBuild = TargetGameBuild };
        _document.Profiles.Add(profile);
        var viewModel = new ProfileViewModel(profile);
        Profiles.Add(viewModel);
        SelectedProfile = viewModel;
        Save();
    }

    private void RenameProfile()
    {
        if (SelectedProfile is null) return;
        var name = NormalizeProfileName(ProfileNameEdit);
        if (name.Length == 0) { StatusMessage = "Profile name cannot be empty."; return; }
        if (Profiles.Any(profile => profile.Id != SelectedProfile.Id && NamesEqual(profile.Name, name)))
        { StatusMessage = $"A profile named '{name}' already exists."; return; }
        SelectedProfile.Name = name;
        ProfileNameEdit = name;
        Save();
    }

    private void DuplicateProfile()
    {
        if (SelectedProfile is null) return;
        var source = SelectedProfile.Model;
        var duplicate = new Profile
        {
            Name = CreateUniqueName($"{source.Name} (copy)"),
            GameBuild = source.GameBuild,
            Packs = source.Packs.Select(pack => new EnabledPack
            {
                PackId = pack.PackId,
                Version = pack.Version,
                Enabled = pack.Enabled,
                Settings = new Dictionary<string, string>(pack.Settings, StringComparer.Ordinal)
            }).ToList()
        };
        _document.Profiles.Add(duplicate);
        var viewModel = new ProfileViewModel(duplicate);
        Profiles.Add(viewModel);
        SelectedProfile = viewModel;
        Save();
    }

    private void DeleteProfile()
    {
        if (SelectedProfile is null || Profiles.Count <= 1) return;
        var removed = SelectedProfile;
        var index = Profiles.IndexOf(removed);
        _document.Profiles.Remove(removed.Model);
        Profiles.Remove(removed);
        SelectedProfile = Profiles[Math.Clamp(index, 0, Profiles.Count - 1)];
        if (_document.ActiveProfileId == removed.Id) _document.ActiveProfileId = SelectedProfile.Id;
        Save();
    }

    private void SetActiveProfile()
    {
        if (SelectedProfile is null) return;
        _document.ActiveProfileId = SelectedProfile.Id;
        StatusMessage = $"Active profile: {SelectedProfile.Name}";
        Save();
    }

    private void RefreshPacks()
    {
        Packs.Clear();
        if (SelectedProfile is null) return;
        foreach (var enabledPack in SelectedProfile.Model.Packs)
        {
            _catalog.TryGetValue(enabledPack.PackId, out var catalogPack);
            Packs.Add(new PackViewModel(enabledPack, catalogPack, SelectedProfile.Model, Save));
        }
        SelectedPack = Packs.FirstOrDefault();
        OnPropertyChanged(nameof(HasSelectedPack));
    }

    private void MovePackUp() => MovePack(-1);
    private void MovePackDown() => MovePack(1);
    private void MovePack(int offset)
    {
        if (SelectedProfile is null || SelectedPack is null) return;
        var oldIndex = Packs.IndexOf(SelectedPack);
        var newIndex = oldIndex + offset;
        if (newIndex < 0 || newIndex >= Packs.Count) return;
        (SelectedProfile.Model.Packs[oldIndex], SelectedProfile.Model.Packs[newIndex]) = (SelectedProfile.Model.Packs[newIndex], SelectedProfile.Model.Packs[oldIndex]);
        Packs.Move(oldIndex, newIndex);
        Save();
        UpdateCommandState();
    }

    private async void Save()
    {
        try { await _profileStore.SaveAsync(_document); }
        catch (Exception exception) { StatusMessage = $"Could not save profiles: {exception.Message}"; }
    }

    private void UpdateCommandState()
    {
        RenameProfileCommand.RaiseCanExecuteChanged();
        DuplicateProfileCommand.RaiseCanExecuteChanged();
        DeleteProfileCommand.RaiseCanExecuteChanged();
        SetActiveProfileCommand.RaiseCanExecuteChanged();
        MovePackUpCommand.RaiseCanExecuteChanged();
        MovePackDownCommand.RaiseCanExecuteChanged();
        AddToProfileCommand.RaiseCanExecuteChanged();
        RemoveFromProfileCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(HasSelectedPack));
    }

    private bool MakeExistingProfileNamesUnique()
    {
        var changed = false;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in _document.Profiles)
        {
            var original = profile.Name ?? string.Empty;
            var baseName = NormalizeProfileName(original);
            if (baseName.Length == 0) baseName = "Profile";
            var unique = baseName;
            var suffix = 2;
            while (!used.Add(unique)) unique = $"{baseName} ({suffix++})";
            if (!string.Equals(original, unique, StringComparison.Ordinal))
            {
                profile.Name = unique;
                profile.UpdatedAt = DateTimeOffset.UtcNow;
                changed = true;
            }
        }
        return changed;
    }

    private string CreateUniqueName(string preferredName)
    {
        var baseName = NormalizeProfileName(preferredName);
        if (baseName.Length == 0) baseName = "Profile";
        var candidate = baseName;
        var suffix = 2;
        while (Profiles.Any(profile => NamesEqual(profile.Name, candidate))) candidate = $"{baseName} ({suffix++})";
        return candidate;
    }

    private static string NormalizeProfileName(string? name) => (name ?? string.Empty).Trim();
    private static bool NamesEqual(string? left, string? right) => string.Equals(NormalizeProfileName(left), NormalizeProfileName(right), StringComparison.OrdinalIgnoreCase);

    private async Task RefreshAsync()
    {
        try
        {
            await RefreshCatalogAsync();
            RefreshPacks();
            StatusMessage = $"Refreshed {InstalledPacks.Count} installed pack(s).";
        }
        catch (Exception exception)
        {
            StatusMessage = $"Could not refresh packs: {exception.Message}";
        }
    }

    private async Task RefreshCatalogAsync()
    {
        _catalog = await _packCatalog.LoadAsync();
        InstalledPacks.Clear();
        foreach (var pack in _catalog.Values.OrderBy(pack => pack.Manifest.Name)) InstalledPacks.Add(new InstalledPackViewModel(pack));
        SelectedInstalledPack = InstalledPacks.FirstOrDefault();
    }

    private async Task InstallPackAsync()
    {
        var source = _packSourcePicker.Pick();
        if (source is null) return;
        try
        {
            var installed = await _packInstaller.InstallAsync(source, replaceExisting: false);
            await RefreshAsync();
            StatusMessage = $"Installed {installed.Manifest.Name} {installed.Manifest.Version}.";
        }
        catch (PackConflictException conflict)
        {
            var answer = System.Windows.MessageBox.Show($"{conflict.Manifest.Name} is already installed. Replace it with version {conflict.Manifest.Version}?", "Replace installed pack?", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning);
            if (answer != System.Windows.MessageBoxResult.Yes) return;
            try
            {
                var installed = await _packInstaller.InstallAsync(source, replaceExisting: true);
                await RefreshAsync();
                StatusMessage = $"Replaced with {installed.Manifest.Name} {installed.Manifest.Version}.";
            }
            catch (Exception exception) { StatusMessage = $"Pack installation failed: {exception.Message}"; }
        }
        catch (Exception exception)
        {
            StatusMessage = $"Pack installation failed: {exception.Message}";
        }
    }

    private void OpenPacksFolder()
    {
        Directory.CreateDirectory(PacksDirectory);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = PacksDirectory, UseShellExecute = true });
    }

    private void AddToProfile()
    {
        if (SelectedProfile is null || SelectedInstalledPack is null) return;
        SelectedProfile.Model.Packs.Add(new EnabledPack { PackId = SelectedInstalledPack.Id, Version = SelectedInstalledPack.Version });
        // Defaults are stored by PackViewModel when RefreshPacks builds the settings, using the correct
        // "keybind:" key even for keybinds whose manifest entry omits "kind".
        RefreshPacks();
        Save();
    }

    private void RemoveFromProfile()
    {
        if (SelectedProfile is null || SelectedPack is null) return;
        var index = Packs.IndexOf(SelectedPack);
        if (index < 0) return;
        SelectedProfile.Model.Packs.RemoveAt(index);
        RefreshPacks();
        Save();
    }
}
