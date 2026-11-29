using Ryreap.ModLoader.Models;

namespace Ryreap.ModLoader.ViewModels;

public sealed class ProfileViewModel(Profile profile) : ObservableObject
{
    public Profile Model { get; } = profile;
    public Guid Id => Model.Id;

    public string Name
    {
        get => Model.Name;
        set
        {
            if (Model.Name == value) return;
            Model.Name = value;
            Model.UpdatedAt = DateTimeOffset.UtcNow;
            OnPropertyChanged();
        }
    }
}
