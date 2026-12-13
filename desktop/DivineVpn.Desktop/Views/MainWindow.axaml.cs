using DivineVpn.Core.Parsers;
using DivineVpn.Desktop.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using QRCoder;

namespace DivineVpn.Desktop.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (Vm != null && Vm.MinimizeToTray && e.CloseReason == WindowCloseReason.WindowClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnClosing(e);
    }

    private void OnNavOverview(object? sender, RoutedEventArgs e) { if (Vm != null) Vm.ActiveTab = NavTab.Overview; }
    private void OnNavServers(object? sender, RoutedEventArgs e) { if (Vm != null) Vm.ActiveTab = NavTab.Servers; }
    private void OnNavBypass(object? sender, RoutedEventArgs e) { if (Vm != null) Vm.ActiveTab = NavTab.Bypass; }
    private void OnNavSubs(object? sender, RoutedEventArgs e) { if (Vm != null) Vm.ActiveTab = NavTab.Subscriptions; }
    private void OnNavLogs(object? sender, RoutedEventArgs e) { if (Vm != null) Vm.ActiveTab = NavTab.Logs; }
    private void OnNavSettings(object? sender, RoutedEventArgs e) { if (Vm != null) Vm.ActiveTab = NavTab.Settings; }

    private async void OnToggleConnectClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.ToggleConnectionAsync();
    }

    private async void OnPasteClipboardClick(object? sender, RoutedEventArgs e)
    {
        if (Vm == null || Clipboard == null) return;
        var text = await Clipboard.GetTextAsync();
        if (!string.IsNullOrWhiteSpace(text))
            Vm.ImportText(text);
    }

    private async void OnPasteAndConnectClick(object? sender, RoutedEventArgs e)
    {
        if (Vm == null || Clipboard == null) return;
        var text = await Clipboard.GetTextAsync();
        if (!string.IsNullOrWhiteSpace(text))
            await Vm.PasteAndConnectAsync(text);
    }

    private async void OnConnectFastestClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.ConnectFastestAsync();
    }

    private async void OnImportFileClick(object? sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import VPN Configuration File",
            AllowMultiple = false
        });

        var file = files.FirstOrDefault();
        if (file == null) return;

        await using var stream = await file.OpenReadAsync();
        using var reader = new StreamReader(stream);
        Vm.ImportText(await reader.ReadToEndAsync());
    }

    private void OnAddManualClick(object? sender, RoutedEventArgs e)
    {
        if (Vm == null || string.IsNullOrWhiteSpace(Vm.ManualConfigInput)) return;
        if (Vm.ImportText(Vm.ManualConfigInput) > 0)
        {
            Vm.ManualConfigInput = string.Empty;
            Vm.IsManualImportOpen = false;
        }
    }

    private void OnToggleManualImportClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) Vm.IsManualImportOpen = !Vm.IsManualImportOpen;
    }

    private async void OnPingAllClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.PingAllServersAsync();
    }

    private void OnSortPingClick(object? sender, RoutedEventArgs e) => Vm?.SortByPing();

    private async void OnRemoveUnreachableClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.RemoveUnreachableServersAsync();
    }

    private async void OnTestDelayClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.TestRealDelayAsync();
    }

    private async void OnSelectServerClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null && sender is Control { Tag: string id })
            await Vm.SelectServerAsync(id);
    }

    private void OnDeleteServerClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null && sender is Control { Tag: string id })
            Vm.DeleteServer(id);
    }

    private async void OnShowQrClick(object? sender, RoutedEventArgs e)
    {
        if (Vm == null || sender is not Control { Tag: string id }) return;
        var item = Vm.VisibleServers.FirstOrDefault(x => x.Id == id);
        if (item == null) return;
        var shareLink = ShareLinkSerializer.ToShareLink(item.Model);
        if (string.IsNullOrWhiteSpace(shareLink)) return;

        using var qrGen = new QRCodeGenerator();
        using var qrData = qrGen.CreateQrCode(shareLink, QRCodeGenerator.ECCLevel.M);
        var bytes = new PngByteQRCode(qrData).GetGraphic(10);

        using var ms = new MemoryStream(bytes);
        var bmp = new Bitmap(ms);

        var copyBtn = new Button { Content = "Copy Share Link", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center };
        copyBtn.Click += async (_, _) =>
        {
            if (Clipboard != null) await Clipboard.SetTextAsync(shareLink);
        };

        var modal = new Window
        {
            Title = item.Name,
            Width = 360,
            Height = 430,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Avalonia.Media.Brush.Parse("#FFFFFF"),
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = item.Name,
                        FontSize = 15,
                        FontWeight = Avalonia.Media.FontWeight.Bold,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center
                    },
                    new Image
                    {
                        Source = bmp,
                        Width = 250,
                        Height = 250,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center
                    },
                    copyBtn
                }
            }
        };

        await modal.ShowDialog(this);
    }

    // Bypass Domain handlers
    private void OnAddDomainBypassClick(object? sender, RoutedEventArgs e) => Vm?.AddDomainBypassRule();
    private void OnPresetIrClick(object? sender, RoutedEventArgs e) => Vm?.AddDomainBypassRule("ir", true, "Iran TLD");
    private void OnPresetLocalClick(object? sender, RoutedEventArgs e) => Vm?.AddDomainBypassRule("local", true, "Local mDNS");
    private void OnPresetGithubClick(object? sender, RoutedEventArgs e) => Vm?.AddDomainBypassRule("github.com", true, "GitHub + subdomains");

    private void OnToggleDomainBypassClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null && sender is ToggleSwitch ts && ts.Tag is string id)
            Vm.ToggleDomainBypass(id, ts.IsChecked == true);
    }

    private void OnRemoveDomainBypassClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null && sender is Control { Tag: string id })
            Vm.RemoveDomainBypass(id);
    }

    // Bypass App handlers
    private void OnAddAppBypassClick(object? sender, RoutedEventArgs e) => Vm?.AddAppBypassRule();

    private async void OnBrowseAppBypassClick(object? sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Application Executable to Bypass",
            AllowMultiple = false
        });
        var file = files.FirstOrDefault();
        if (file == null) return;

        var path = file.TryGetLocalPath();
        var name = Path.GetFileName(path ?? file.Name);
        Vm.AddAppBypassRule(name, Path.GetFileNameWithoutExtension(name), path);
    }

    private void OnToggleAppBypassClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null && sender is ToggleSwitch ts && ts.Tag is string id)
            Vm.ToggleAppBypass(id, ts.IsChecked == true);
    }

    private void OnRemoveAppBypassClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null && sender is Control { Tag: string id })
            Vm.RemoveAppBypass(id);
    }

    private void OnRefreshRunningAppsClick(object? sender, RoutedEventArgs e) => Vm?.RefreshRunningApps();

    private void OnQuickBypassRunningAppClick(object? sender, RoutedEventArgs e)
    {
        if (Vm == null || sender is not Control { Tag: string procName }) return;
        var entry = Vm.RunningApps.FirstOrDefault(a => a.ProcessName.Equals(procName, StringComparison.OrdinalIgnoreCase));
        Vm.AddAppBypassRule(procName, entry?.DisplayName, entry?.ExecutablePath);
    }

    // Subscriptions
    private async void OnAddSubClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.AddOrUpdateSubscriptionAsync(Vm.NewSubUrl, Vm.NewSubName);
    }

    private async void OnUpdateAllSubsClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.UpdateAllSubscriptionsAsync();
    }

    private async void OnUpdateOneSubClick(object? sender, RoutedEventArgs e)
    {
        if (Vm == null || sender is not Control { Tag: string id }) return;
        var sub = Vm.Subscriptions.FirstOrDefault(s => s.Id == id);
        if (sub != null) await Vm.AddOrUpdateSubscriptionAsync(sub.Url, sub.Name, sub.Id);
    }

    private void OnDeleteSubClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null && sender is Control { Tag: string id })
            Vm.DeleteSubscription(id);
    }

    // Logs & Settings
    private async void OnCopyLogsClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null && Clipboard != null)
            await Clipboard.SetTextAsync(string.Join(Environment.NewLine, Vm.Logs));
    }

    private void OnClearLogsClick(object? sender, RoutedEventArgs e) => Vm?.Logs.Clear();

    private async void OnCopyConfigClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null && Clipboard != null)
            await Clipboard.SetTextAsync(Vm.ActiveConfigJson);
    }

    private async void OnDownloadCoreClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.DownloadCoreManualAsync();
    }

    private async void OnCheckUpdatesClick(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Vm.CheckForUpdatesAsync();
    }

    private async void OnOpenUpdateClick(object? sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        var shouldShutdown = await Vm.DownloadAndInstallUpdateAsync();
        if (shouldShutdown && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Vm.Dispose();
            desktop.Shutdown();
        }
    }
    private void OnDismissUpdateClick(object? sender, RoutedEventArgs e) => Vm?.DismissUpdateBanner();
}
