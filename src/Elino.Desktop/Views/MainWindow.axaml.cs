using Avalonia.Controls;
using Avalonia.Input;
using Elino.Desktop.ViewModels;

namespace Elino.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        KeyDown += OnMainWindowKeyDown;
    }

    private async void OnMainWindowKeyDown(object? sender, KeyEventArgs e)
    {
        // Built-in keyboard shortcut Ctrl+Alt+E to toggle VPN connection
        if (e.Key == Key.E && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Alt))
        {
            if (DataContext is MainWindowViewModel vm)
            {
                await vm.Dashboard.ToggleConnectionCommand.ExecuteAsync(null);
            }
        }
    }
}
