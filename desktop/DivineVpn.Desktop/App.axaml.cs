using DivineVpn.Core.Engine;
using DivineVpn.Core.Platform;
using DivineVpn.Core.Services;
using DivineVpn.Desktop.ViewModels;
using DivineVpn.Desktop.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace DivineVpn.Desktop;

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
                deferInitialLoad: true,
                killSwitchAdapter: new DesktopKillSwitchAdapter(storage));

            var appIcon = LoadAppIcon();
            var splash = new SplashWindow();
            if (appIcon != null) splash.Icon = appIcon;
            splash.SetVersion(engine.CurrentVersion);
            desktop.MainWindow = splash;
            splash.Show();

            var progress = new Progress<string>(msg => splash.SetStatus(msg));
            await engine.InitializeAsync(progress);

            var startupReport = engine.LastStartupCheck;
            if (startupReport is { HasAnyIssues: true })
            {
                var decision = await splash.ShowStartupIssuesAndWaitAsync(
                    startupReport,
                    () => Task.Run(() => engine.RunStartupChecks()));

                if (decision == SplashDecision.Exit)
                {
                    splash.Close();
                    desktop.Shutdown();
                    return;
                }
            }

            _vm = new MainViewModel(engine);
            if (engine.LastStartupCheck is { HasAnyIssues: true } activeReport)
            {
                _vm.StatusMessage = $"Warning: {string.Join(" | ", activeReport.Issues.Select(i => i.Title))}";
            }
            _mainWindow = new MainWindow { DataContext = _vm };
            if (appIcon != null) _mainWindow.Icon = appIcon;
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
        var showItem = new NativeMenuItem("Open DivineVpn");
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
            Icon = LoadAppIcon(),
            ToolTipText = "DivineVpn",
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

    private static Avalonia.Controls.WindowIcon? LoadAppIcon()
    {
        try
        {
            using var stream = Avalonia.Platform.AssetLoader.Open(new System.Uri("avares://DivineVpn/Assets/divine-logo.png"));
            return new Avalonia.Controls.WindowIcon(stream);
        }
        catch
        {
            return null;
        }
    }
}
