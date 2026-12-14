using System.IO;
using System.Windows;
using System.Windows.Input;
using PoB2Overlay.Builds;
using PoB2Overlay.Models;

namespace PoB2Overlay.UI;

public partial class ImportDialog : Window
{
    private readonly BuildLibraryService _buildLibrary;
    private IReadOnlyList<DiscoveredBuildFile> _discovered = Array.Empty<DiscoveredBuildFile>();

    public ImportDialog(BuildLibraryService buildLibrary)
    {
        _buildLibrary = buildLibrary;
        InitializeComponent();
        RefreshLocalBuilds();
    }

    public LoadBuildResponse? LoadedBuild { get; private set; }

    private void RefreshLocalBuilds()
    {
        _discovered = _buildLibrary.DiscoverLocalBuilds();
        BuildsList.Items.Clear();
        foreach (var b in _discovered)
        {
            BuildsList.Items.Add($"{b.DisplayName}  ({b.LastWriteTimeUtc.ToLocalTime():yyyy-MM-dd HH:mm})");
        }
        if (_discovered.Count == 0)
        {
            StatusLabel.Text = $"No .xml builds found in {_buildLibrary.GetBuildsDirectory()}";
        }
        else
        {
            StatusLabel.Text = string.Empty;
        }
    }

    private void RefreshBtn_Click(object sender, RoutedEventArgs e) => RefreshLocalBuilds();

    private async void BrowseBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select Path of Building (PoE2) XML Build",
            Filter = "PoB2 Build XML (*.xml)|*.xml|All files (*.*)|*.*",
            InitialDirectory = Directory.Exists(_buildLibrary.GetBuildsDirectory())
                ? _buildLibrary.GetBuildsDirectory()
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
        };
        if (dlg.ShowDialog(this) == true)
        {
            await LoadXmlAsync(dlg.FileName);
        }
    }

    private async void LoadSelectedBtn_Click(object sender, RoutedEventArgs e)
    {
        if (BuildsList.SelectedIndex >= 0 && BuildsList.SelectedIndex < _discovered.Count)
        {
            await LoadXmlAsync(_discovered[BuildsList.SelectedIndex].FullPath);
        }
    }

    private async void BuildsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (BuildsList.SelectedIndex >= 0 && BuildsList.SelectedIndex < _discovered.Count)
        {
            await LoadXmlAsync(_discovered[BuildsList.SelectedIndex].FullPath);
        }
    }

    private async void ImportBtn_Click(object sender, RoutedEventArgs e)
    {
        string raw = CodeOrUrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(raw))
        {
            StatusLabel.Text = "Paste a PoB2 share code or URL first.";
            return;
        }

        SetBusy(true, "Importing & calculating build...");
        try
        {
            LoadedBuild = await _buildLibrary.ActivateImportedCodeOrUrlAsync(raw);
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            StatusLabel.Text = ex.Message;
            SetBusy(false, ex.Message);
        }
    }

    private async Task LoadXmlAsync(string path)
    {
        SetBusy(true, "Loading build XML...");
        try
        {
            LoadedBuild = await _buildLibrary.ActivateXmlFileAsync(path);
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            SetBusy(false, ex.Message);
        }
    }

    private void SetBusy(bool busy, string status)
    {
        IsEnabled = !busy;
        StatusLabel.Text = status;
    }
}
