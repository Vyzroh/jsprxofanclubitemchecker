using System.IO;
using System.Windows;
using System.Windows.Input;
using PoB2Overlay.Builds;
using PoB2Overlay.Models;
using PoB2Overlay.PoeApi;

namespace PoB2Overlay.UI;

public partial class ImportDialog : Window
{
    private readonly BuildLibraryService _buildLibrary;
    private readonly PoeOAuthService? _poeAuth;
    private readonly PoeApiClient? _poeApi;
    private IReadOnlyList<DiscoveredBuildFile> _discovered = Array.Empty<DiscoveredBuildFile>();
    private IReadOnlyList<PoeCharacterSummary> _characters = Array.Empty<PoeCharacterSummary>();
    private CancellationTokenSource? _signInCts;

    public ImportDialog(BuildLibraryService buildLibrary, PoeOAuthService? poeAuth = null, PoeApiClient? poeApi = null)
    {
        _buildLibrary = buildLibrary;
        _poeAuth = poeAuth;
        _poeApi = poeApi;
        InitializeComponent();
        RefreshLocalBuilds();
        Loaded += async (_, _) => await RefreshPoeAccountAsync();
        Closed += (_, _) => _signInCts?.Cancel();
    }

    private void UpdatePoeControls(string? status = null)
    {
        bool configured = _poeAuth?.Config.IsConfigured == true && _poeApi is not null;
        bool signedIn = configured && _poeAuth!.IsSignedIn;
        PoeLoginBtn.IsEnabled = configured && !signedIn;
        PoeLogoutBtn.IsEnabled = signedIn;
        PoeCharacterBox.IsEnabled = signedIn && _characters.Count > 0;
        PoeImportBtn.IsEnabled = signedIn && _characters.Count > 0;

        if (status is not null)
        {
            PoeStatusLabel.Text = status;
        }
        else if (!configured)
        {
            PoeStatusLabel.Text = "Import your character in Path of Building (PoE2) and save it. The overlay loads the saved build automatically.";
        }
        else if (!signedIn)
        {
            PoeStatusLabel.Text = "Log in to import a character's gear, skills and passive tree.";
        }
        else
        {
            PoeStatusLabel.Text = $"Signed in as {_poeAuth!.Username ?? "your account"}.";
        }
    }

    private async Task RefreshPoeAccountAsync()
    {
        UpdatePoeControls();
        if (_poeAuth is null || _poeApi is null || !_poeAuth.Config.IsConfigured || !_poeAuth.IsSignedIn)
        {
            return;
        }

        try
        {
            PoeStatusLabel.Text = "Loading characters...";
            _characters = await _poeApi.ListCharactersAsync();
            PoeCharacterBox.Items.Clear();
            foreach (var c in _characters)
            {
                PoeCharacterBox.Items.Add($"{c.Name}  (Lv {c.Level} {c.Class}{(string.IsNullOrEmpty(c.League) ? "" : ", " + c.League)})");
            }

            int idx = 0;
            var activeName = (_buildLibrary.ActiveBuildKey ?? string.Empty).StartsWith("poe:", StringComparison.Ordinal)
                ? _buildLibrary.ActiveBuildKey![4..]
                : null;
            if (activeName is not null)
            {
                int found = _characters.ToList().FindIndex(c => c.Name.Equals(activeName, StringComparison.OrdinalIgnoreCase));
                idx = found >= 0 ? found : 0;
            }
            PoeCharacterBox.SelectedIndex = _characters.Count > 0 ? idx : -1;
            UpdatePoeControls(_characters.Count == 0
                ? $"Signed in as {_poeAuth.Username ?? "your account"}, but there are no Path of Exile 2 characters."
                : null);
        }
        catch (Exception ex)
        {
            _characters = Array.Empty<PoeCharacterSummary>();
            UpdatePoeControls(ex.Message);
        }
    }

    private async void PoeLoginBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_poeAuth is null)
        {
            return;
        }

        _signInCts?.Cancel();
        _signInCts = new CancellationTokenSource();
        PoeLoginBtn.IsEnabled = false;
        PoeStatusLabel.Text = "Finish signing in in your browser...";
        try
        {
            await _poeAuth.SignInAsync(_signInCts.Token);
            await RefreshPoeAccountAsync();
        }
        catch (OperationCanceledException)
        {
            UpdatePoeControls();
        }
        catch (Exception ex)
        {
            UpdatePoeControls(ex.Message);
        }
    }

    private void PoeLogoutBtn_Click(object sender, RoutedEventArgs e)
    {
        _poeAuth?.SignOut();
        _characters = Array.Empty<PoeCharacterSummary>();
        PoeCharacterBox.Items.Clear();
        UpdatePoeControls("Logged out. To remove this app's access fully, revoke it under Manage Applications on pathofexile.com.");
    }

    private async void PoeImportBtn_Click(object sender, RoutedEventArgs e)
    {
        int i = PoeCharacterBox.SelectedIndex;
        if (i < 0 || i >= _characters.Count)
        {
            return;
        }

        SetBusy(true, $"Importing {_characters[i].Name} from Path of Exile...");
        try
        {
            LoadedBuild = await _buildLibrary.ActivatePoeCharacterAsync(_characters[i].Name);
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            SetBusy(false, ex.Message);
        }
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
