using Forms = System.Windows.Forms;

namespace Ryreap.ModLoader.Services;

public sealed class PackSourcePicker
{
    public string? Pick()
    {
        var choice = System.Windows.MessageBox.Show("Choose Yes for a .zip pack, or No for a folder containing pack.json.", "Install pack", System.Windows.MessageBoxButton.YesNoCancel, System.Windows.MessageBoxImage.Question);
        if (choice == System.Windows.MessageBoxResult.Cancel) return null;
        if (choice == System.Windows.MessageBoxResult.Yes)
        {
            var fileDialog = new Microsoft.Win32.OpenFileDialog { Filter = "Pack archives (*.zip)|*.zip", CheckFileExists = true, Multiselect = false };
            return fileDialog.ShowDialog() == true ? fileDialog.FileName : null;
        }

        using var folderDialog = new Forms.FolderBrowserDialog { Description = "Choose the folder that contains pack.json", UseDescriptionForTitle = true };
        return folderDialog.ShowDialog() == Forms.DialogResult.OK ? folderDialog.SelectedPath : null;
    }
}
