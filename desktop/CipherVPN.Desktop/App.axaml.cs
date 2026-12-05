using CipherVPN.Core.Engine;
using CipherVPN.Core.Platform;
using CipherVPN.Core.Services;
using CipherVPN.Desktop.ViewModels;
using CipherVPN.Desktop.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace CipherVPN.Desktop;

public partial class App : Application
{
    private MainViewModel? _vm;
    private MainWindow? _mainWindow;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override async void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var storage = new StorageService();
            var engine = new VpnEngineController(
                storage,
                new DesktopSystemProxyAdapter(storage),
                new DesktopCoreProcessRunner(storage),
                new DesktopNetworkChangeSource(),
                new DesktopProcessDiscovery(),
                deferInitialLoad: true);

            var splash = new SplashWindow();
            splash.SetVersion(engine.CurrentVersion);
            desktop.MainWindow = splash;
            splash.Show();

            var progress = new Progress<string>(msg => splash.SetStatus(msg));
            await engine.InitializeAsync(progress);

            _vm = new MainViewModel(engine);
            _mainWindow = new MainWindow { DataContext = _vm };
            desktop.MainWindow = _mainWindow;
            desktop.Exit += (_, _) => _vm?.Dispose();

            SetupTrayIcon(desktop);
            _mainWindow.Show();
            splash.Close();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void SetupTrayIcon(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var showItem = new NativeMenuItem("Open cipherVPN");
        showItem.Click += (_, _) => ShowMainWindow();

        var toggleItem = new NativeMenuItem("Connect / Disconnect");
        toggleItem.Click += async (_, _) =>
        {
            if (_vm != null) await _vm.ToggleConnectionAsync();
        };

        var exitItem = new NativeMenuItem("Quit");
        exitItem.Click += (_, _) =>
        {
            _vm?.Dispose();
            desktop.Shutdown();
        };

        var menu = new NativeMenu();
        menu.Items.Add(showItem);
        menu.Items.Add(toggleItem);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exitItem);

        var tray = new TrayIcon
        {
            ToolTipText = "cipherVPN",
            Menu = menu,
            IsVisible = true
        };
        tray.Clicked += (_, _) => ShowMainWindow();

        TrayIcon.SetIcons(this, new TrayIcons { tray });
    }

    private void ShowMainWindow()
    {
        if (_mainWindow == null) return;
        _mainWindow.Show();
        _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
    }
}
