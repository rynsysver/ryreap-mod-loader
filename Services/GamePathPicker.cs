namespace Ryreap.ModLoader.Services;

/// <summary>Asks the user to choose paths. An interface so tests can supply paths without dialogs.</summary>
public interface IGamePathPicker
{
    string? PickGameFolder(string? currentPath);
    string? PickLauncher(string? currentPath);
}

public sealed class GamePathPicker : IGamePathPicker
{
    public string? PickGameFolder(string? currentPath)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose the MeowNet game folder", Multiselect = false };
        if (!string.IsNullOrWhiteSpace(currentPath) && Directory.Exists(currentPath)) dialog.InitialDirectory = currentPath;
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public string? PickLauncher(string? currentPath)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose the MeowNet launcher",
            Filter = "Programs (*.exe)|*.exe",
            CheckFileExists = true,
            Multiselect = false
        };
        var folder = string.IsNullOrWhiteSpace(currentPath) ? null : Path.GetDirectoryName(currentPath);
        if (folder is not null && Directory.Exists(folder)) dialog.InitialDirectory = folder;
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
