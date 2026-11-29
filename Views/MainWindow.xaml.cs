using Ryreap.ModLoader.ViewModels;
using System.Windows.Input;

namespace Ryreap.ModLoader.Views;

public partial class MainWindow : System.Windows.Window
{
    private readonly MainViewModel _viewModel = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        Loaded += async (_, _) => await _viewModel.InitializeAsync();
    }

    private void KeybindCapture_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (sender is not System.Windows.Controls.TextBox textBox || textBox.Tag is not SettingViewModel setting) return;
        e.Handled = true;
        if (e.Key is Key.Tab or Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        setting.Value = key is Key.Back or Key.Delete ? string.Empty : key.ToString();
        textBox.Text = setting.Value;
    }
}
