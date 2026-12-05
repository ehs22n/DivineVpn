using Avalonia.Controls;
using Avalonia.Threading;

namespace CipherVPN.Desktop.Views;

public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
    }

    public void SetVersion(string version)
    {
        VersionText.Text = $"v{version} · sing-box 1.14.7";
    }

    public void SetStatus(string status)
    {
        Dispatcher.UIThread.Post(() => StatusText.Text = status);
    }
}
