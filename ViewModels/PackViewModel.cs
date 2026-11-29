using Ryreap.ModLoader.Models;
using Ryreap.ModLoader.Services;
using System.Collections.ObjectModel;

namespace Ryreap.ModLoader.ViewModels;

public sealed class PackViewModel : ObservableObject
{
    private readonly EnabledPack _enabledPack;
    private readonly CatalogPack? _catalogPack;

    private readonly Action _onChanged;
    private readonly Profile _profile;

    public PackViewModel(EnabledPack enabledPack, CatalogPack? catalogPack, Profile profile, Action onChanged)
    {
        _enabledPack = enabledPack;
        _catalogPack = catalogPack;
        _profile = profile;
        _onChanged = onChanged;
        Settings = [];
        ResetToDefaultsCommand = new RelayCommand(ResetToDefaults, () => Settings.Count > 0);
        BuildSettings();
    }

    public string Id => _enabledPack.PackId;
    public string Name => _catalogPack?.Manifest.Name is { Length: > 0 } name ? name : _enabledPack.PackId;
    public string Version => _catalogPack?.Manifest.Version is { Length: > 0 } version ? version : _enabledPack.Version;
    public string Author => string.IsNullOrWhiteSpace(_catalogPack?.Manifest.Author) ? "Unknown" : _catalogPack.Manifest.Author;
    public string GameBuild => _catalogPack?.Manifest.GameBuild ?? "Unknown";
    public bool MatchesTargetBuild => GameBuild == MainViewModel.TargetGameBuild;
    public bool IsVerified => _catalogPack?.Verification.IsValid == true;
    public bool NeedsWarning => !IsVerified || !MatchesTargetBuild;
    public bool ShowWarning => NeedsWarning && WarningText.Length > 0;
    public string WarningText => _catalogPack is null
        ? "This pack is not installed. Install it again or remove it from the profile."
        : !MatchesTargetBuild
        ? $"Pack targets build {GameBuild}; Ryreap supports build {MainViewModel.TargetGameBuild}."
        : !IsVerified ? "Pack is unverified or one or more files failed hash verification." : string.Empty;
    public ObservableCollection<SettingViewModel> Settings { get; }
    public bool HasSettings => Settings.Count > 0;
    public RelayCommand ResetToDefaultsCommand { get; }
    public bool HasKeybindConflicts => Settings.Any(setting => setting.HasKeybindConflict);

    /// <summary>
    /// Flags each of this pack's non-empty keybinds that is also bound by a different pack in the same profile.
    /// Empty keybinds are ignored, and the pack is never compared with itself.
    /// </summary>
    public void RefreshKeybindConflicts()
    {
        var keysUsedByOtherPacks = _profile.Packs
            .Where(pack => !ReferenceEquals(pack, _enabledPack))
            .SelectMany(pack => pack.Settings)
            .Where(pair => pair.Key.StartsWith("keybind:", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(pair.Value))
            .Select(pair => pair.Value.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var setting in Settings)
            setting.HasKeybindConflict = setting.Kind == PackSettingKind.Keybind
                && !string.IsNullOrWhiteSpace(setting.Value)
                && keysUsedByOtherPacks.Contains(setting.Value.Trim());
        OnPropertyChanged(nameof(HasKeybindConflicts));
    }

    private void BuildSettings()
    {
        Settings.Clear();
        if (_catalogPack is null) return;
        var definitions = _catalogPack.Manifest.Settings.Concat(_catalogPack.Manifest.Keybinds).ToList();
        foreach (var originalDefinition in definitions)
        {
            var definition = _catalogPack.Manifest.Keybinds.Contains(originalDefinition) && originalDefinition.Kind != PackSettingKind.Keybind
                ? new PackSettingDefinition { Id = originalDefinition.Id, Label = originalDefinition.Label, Kind = PackSettingKind.Keybind, Description = originalDefinition.Description, DefaultValue = originalDefinition.DefaultValue }
                : originalDefinition;
            if (string.IsNullOrWhiteSpace(definition.Id)) continue;
            var kindKey = SettingStorageKey(definition);
            _enabledPack.Settings.TryGetValue(kindKey, out var saved);
            Settings.Add(new SettingViewModel(definition, saved, (id, value) =>
            {
                _enabledPack.Settings[kindKey] = value;
                _profile.UpdatedAt = DateTimeOffset.UtcNow;
                _onChanged();
                RefreshKeybindConflicts();
            }));
        }
        ResetToDefaultsCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(HasSettings));
        RefreshKeybindConflicts();
    }

    private static string SettingStorageKey(PackSettingDefinition definition) =>
        $"{(definition.Kind == PackSettingKind.Keybind ? "keybind" : "setting")}:{definition.Id}";
    public static string GetStorageKey(PackSettingDefinition definition) => SettingStorageKey(definition);

    private void ResetToDefaults()
    {
        foreach (var setting in Settings) setting.Reset();
        _onChanged();
    }

    public bool Enabled
    {
        get => _enabledPack.Enabled;
        set
        {
            if (_enabledPack.Enabled == value) return;
            _enabledPack.Enabled = value;
            OnPropertyChanged();
            _onChanged();
        }
    }
}
