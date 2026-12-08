using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using DivineVpn.Core.Services;

namespace DivineVpn.Desktop.Views;

public enum SplashDecision
{
    Continue,
    Exit
}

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

    public Task<SplashDecision> ShowStartupIssuesAndWaitAsync(
        StartupCheckReport initialReport,
        Func<Task<StartupCheckReport>> recheckAsync)
    {
        var tcs = new TaskCompletionSource<SplashDecision>();

        void RenderReport(StartupCheckReport report)
        {
            BusyBar.IsIndeterminate = false;
            BusyBar.Value = 100;
            IssuesList.Children.Clear();

            bool hasErrors = report.HasBlockingErrors;
            IssuesPanel.Background = Brush.Parse(hasErrors ? "#FEF2F2" : "#FFFBEB");
            IssuesPanel.BorderBrush = Brush.Parse(hasErrors ? "#FCA5A5" : "#FCD34D");
            IssuesHeader.Foreground = Brush.Parse(hasErrors ? "#991B1B" : "#92400E");
            IssuesHeader.Text = hasErrors
                ? "VPN Conflict / Startup Error Detected"
                : "Environment Warning Detected";

            StatusText.Text = hasErrors
                ? "Please resolve conflicting VPN/environment issues before connecting."
                : "Review environment warnings or click Continue Anyway.";

            foreach (var issue in report.Issues)
            {
                bool isErr = issue.Severity == StartupIssueSeverity.Error;
                var card = new Border
                {
                    Background = Brush.Parse("#FFFFFF"),
                    BorderBrush = Brush.Parse(isErr ? "#FECACA" : "#FDE68A"),
                    BorderThickness = new Avalonia.Thickness(1),
                    CornerRadius = new Avalonia.CornerRadius(6),
                    Padding = new Avalonia.Thickness(10, 8),
                    Child = new StackPanel
                    {
                        Spacing = 3,
                        Children =
                        {
                            new TextBlock
                            {
                                Text = $"{(isErr ? "[ERROR]" : "[WARN]")} {issue.Title}",
                                FontWeight = FontWeight.SemiBold,
                                FontSize = 12.5,
                                Foreground = Brush.Parse(isErr ? "#B91C1C" : "#B45309"),
                                TextWrapping = TextWrapping.Wrap
                            },
                            new TextBlock
                            {
                                Text = issue.Detail,
                                FontSize = 11.5,
                                Foreground = Brush.Parse("#475569"),
                                TextWrapping = TextWrapping.Wrap
                            }
                        }
                    }
                };
                IssuesList.Children.Add(card);
            }

            IssuesPanel.IsVisible = true;
        }

        async void OnRecheck(object? s, Avalonia.Interactivity.RoutedEventArgs e)
        {
            RecheckBtn.IsEnabled = false;
            ContinueBtn.IsEnabled = false;
            BusyBar.IsIndeterminate = true;
            StatusText.Text = "Re-checking active VPNs & network health…";

            var next = await recheckAsync();
            if (!next.HasAnyIssues)
            {
                IssuesPanel.IsVisible = false;
                StatusText.Text = "All startup checks passed.";
                tcs.TrySetResult(SplashDecision.Continue);
                return;
            }

            RenderReport(next);
            RecheckBtn.IsEnabled = true;
            ContinueBtn.IsEnabled = true;
        }

        void OnContinue(object? s, Avalonia.Interactivity.RoutedEventArgs e)
        {
            tcs.TrySetResult(SplashDecision.Continue);
        }

        void OnExit(object? s, Avalonia.Interactivity.RoutedEventArgs e)
        {
            tcs.TrySetResult(SplashDecision.Exit);
        }

        Dispatcher.UIThread.Post(() =>
        {
            RecheckBtn.Click += OnRecheck;
            ContinueBtn.Click += OnContinue;
            ExitBtn.Click += OnExit;
            Closed += (_, _) => tcs.TrySetResult(SplashDecision.Exit);
            RenderReport(initialReport);
        });

        return tcs.Task;
    }
}
