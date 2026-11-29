using Ryreap.ModLoader.Services;

namespace Ryreap.ModLoader.ViewModels;

public sealed class InstalledPackViewModel(CatalogPack pack)
{
    public string Id => pack.Manifest.Id;
    public string Name => pack.Manifest.Name;
    public string Version => pack.Manifest.Version;
    public string DisplayName => $"{Name} ({Version})";
}
