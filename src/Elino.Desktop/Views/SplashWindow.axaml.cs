using Avalonia.Controls;

namespace Elino.Desktop.Views;

public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
    }

    public void UpdateStatus(string text)
    {
        StatusTextBlock.Text = text;
    }
}
