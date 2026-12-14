using System.Diagnostics;
using System.Windows;
using PoB2Overlay.Updates;
using WpfBrush = System.Windows.Media.SolidColorBrush;
using WpfColor = System.Windows.Media.Color;

namespace PoB2Overlay.UI;

public enum UpdateDialogOutcome
{
    Later,
    Skip,
    ReadyToInstall
}

/// <summary>Shows a newer release, then downloads and checks it when the user agrees.</summary>
public partial class UpdateDialog : Window
{
    private static readonly WpfBrush ErrorBrush = new(WpfColor.FromRgb(0xFF, 0x94, 0x94));
    private static readonly WpfBrush NormalBrush = new(WpfColor.FromRgb(0x8C, 0x90, 0x99));

    private readonly UpdateService _service;
    private readonly UpdateInfo _update;
    private readonly string _installDir;
    private CancellationTokenSource? _downloadCts;

    public UpdateDialog(UpdateService service, UpdateInfo update, string installDir)
    {
        InitializeComponent();
        _service = service;
        _update = update;
        _installDir = installDir;

        HeadlineLabel.Text = $"Version {update.Version} is available";
        SubLabel.Text = $"You have version {service.CurrentVersion}. {update.Name}"
            + (update.IsPrerelease ? " (pre-release)" : "")
            + ". The overlay downloads the release, checks it against its published checksum, and restarts. Your settings and builds are kept.";
        NotesText.Text = string.IsNullOrWhiteSpace(update.Notes) ? "No release notes." : update.Notes.Trim();

        if (!UpdateInstaller.CanWriteTo(installDir))
        {
            UpdateBtn.IsEnabled = false;
            ShowError($"The overlay can't write to {installDir}. Move the overlay folder somewhere you can write to (for example Documents), or download the new version from the release page.");
        }

        Closing += (_, e) =>
        {
            if (_downloadCts is not null && Outcome != UpdateDialogOutcome.ReadyToInstall)
            {
                _downloadCts.Cancel();
            }
        };
    }

    public UpdateDialogOutcome Outcome { get; private set; } = UpdateDialogOutcome.Later;

    /// <summary>The unpacked, verified release, set when <see cref="Outcome"/> is ReadyToInstall.</summary>
    public string? StagedDir { get; private set; }

    private async void UpdateBtn_Click(object sender, RoutedEventArgs e)
    {
        UpdateBtn.IsEnabled = false;
        SkipBtn.IsEnabled = false;
        LaterBtn.Content = "Cancel";
        DownloadProgress.Visibility = Visibility.Visible;
        DownloadProgress.Value = 0;
        StatusLabel.Foreground = NormalBrush;
        StatusLabel.Text = "Downloading...";

        _downloadCts = new CancellationTokenSource();
        var progress = new Progress<double>(p =>
        {
            DownloadProgress.Value = p;
            long mb = _update.ZipSize / (1024 * 1024);
            StatusLabel.Text = mb > 0 ? $"Downloading... {p:P0} of {mb} MB" : $"Downloading... {p:P0}";
        });

        try
        {
            StagedDir = await _service.DownloadAndVerifyAsync(_update, progress, _downloadCts.Token);
            StatusLabel.Text = "Checksum OK. Restarting...";
            Outcome = UpdateDialogOutcome.ReadyToInstall;
            DialogResult = true;
        }
        catch (OperationCanceledException)
        {
            Close();
        }
        catch (Exception ex)
        {
            DownloadProgress.Visibility = Visibility.Collapsed;
            ShowError(ex is UpdateException ? ex.Message : $"The update failed: {ex.Message}");
            UpdateBtn.IsEnabled = true;
            UpdateBtn.Content = "Try Again";
            SkipBtn.IsEnabled = true;
            LaterBtn.Content = "Later";
        }
        finally
        {
            _downloadCts?.Dispose();
            _downloadCts = null;
        }
    }

    private void ShowError(string message)
    {
        StatusLabel.Foreground = ErrorBrush;
        StatusLabel.Text = message;
    }

    private void SkipBtn_Click(object sender, RoutedEventArgs e)
    {
        Outcome = UpdateDialogOutcome.Skip;
        Close();
    }

    private void LaterBtn_Click(object sender, RoutedEventArgs e)
    {
        _downloadCts?.Cancel();
        Outcome = UpdateDialogOutcome.Later;
        Close();
    }

    private void ReleaseLink_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            string url = Uri.TryCreate(_update.HtmlUrl, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.Host == "github.com"
                ? u.AbsoluteUri
                : UpdateService.ReleasesPageUrl;
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
        }
    }
}
