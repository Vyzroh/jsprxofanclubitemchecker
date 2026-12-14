using System.Drawing;
using System.Windows.Forms;

namespace PoB2Overlay.UI;

public sealed class TrayController : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _buildStatusItem;
    private readonly ToolStripMenuItem _quality20Item;
    private readonly ToolStripMenuItem _restoreClipboardItem;
    private readonly ToolStripMenuItem _followLatestItem;
    private readonly ToolStripMenuItem _syncCharacterItem;
    private readonly ToolStripMenuItem _checkUpdatesItem;
    private Action? _balloonClickAction;

    public TrayController(bool quality20Default, bool restoreClipboardDefault, bool followLatestDefault = true)
    {
        _buildStatusItem = new ToolStripMenuItem("Build: None loaded") { Enabled = false };
        var selectImportItem = new ToolStripMenuItem("Select / Import Build...");
        selectImportItem.Click += (_, _) => ImportBuildRequested?.Invoke();

        var reloadItem = new ToolStripMenuItem("Reload Active Build");
        reloadItem.Click += (_, _) => ReloadBuildRequested?.Invoke();

        _syncCharacterItem = new ToolStripMenuItem("Sync Character from Path of Exile") { Visible = false };
        _syncCharacterItem.Click += (_, _) => SyncCharacterRequested?.Invoke();

        _followLatestItem = new ToolStripMenuItem("Follow Latest Saved PoB2 Build")
        {
            Checked = followLatestDefault,
            CheckOnClick = true,
            ToolTipText = "Switch the overlay to whichever build you last saved in Path of Building (PoE2)."
        };
        _followLatestItem.CheckedChanged += (_, _) => FollowLatestToggled?.Invoke(_followLatestItem.Checked);

        var showLastItem = new ToolStripMenuItem("Show Last Item Check");
        showLastItem.Click += (_, _) => ShowLastEvaluationRequested?.Invoke();

        _quality20Item = new ToolStripMenuItem("Compare at 20% Quality")
        {
            Checked = quality20Default,
            CheckOnClick = true
        };
        _quality20Item.CheckedChanged += (_, _) => QualityModeToggled?.Invoke(_quality20Item.Checked);

        _restoreClipboardItem = new ToolStripMenuItem("Restore Prior Clipboard")
        {
            Checked = restoreClipboardDefault,
            CheckOnClick = true
        };
        _restoreClipboardItem.CheckedChanged += (_, _) => RestoreClipboardToggled?.Invoke(_restoreClipboardItem.Checked);

        var settingsItem = new ToolStripMenuItem("Settings...");
        settingsItem.Click += (_, _) => SettingsRequested?.Invoke();

        _checkUpdatesItem = new ToolStripMenuItem("Check for Updates...");
        _checkUpdatesItem.Click += (_, _) => CheckForUpdatesRequested?.Invoke();

        var exitItem = new ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => ExitRequested?.Invoke();

        var menu = new ContextMenuStrip();
        menu.Items.Add(_buildStatusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(selectImportItem);
        menu.Items.Add(reloadItem);
        menu.Items.Add(_syncCharacterItem);
        menu.Items.Add(showLastItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_quality20Item);
        menu.Items.Add(_restoreClipboardItem);
        menu.Items.Add(_followLatestItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(_checkUpdatesItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = SystemIcons.Shield,
            Text = "PoB2 Standalone Overlay (Ctrl+D in PoE2)",
            Visible = true,
            ContextMenuStrip = menu
        };
        _notifyIcon.DoubleClick += (_, _) => ImportBuildRequested?.Invoke();
        _notifyIcon.BalloonTipClicked += (_, _) =>
        {
            var action = _balloonClickAction;
            _balloonClickAction = null;
            action?.Invoke();
        };
    }

    public event Action? ImportBuildRequested;
    public event Action? ReloadBuildRequested;
    public event Action? ShowLastEvaluationRequested;
    public event Action? SyncCharacterRequested;
    public event Action<bool>? FollowLatestToggled;
    public event Action<bool>? QualityModeToggled;
    public event Action<bool>? RestoreClipboardToggled;
    public event Action? ExitRequested;
    public event Action? SettingsRequested;
    public event Action? CheckForUpdatesRequested;

    private string _hotkeyLabel = "Ctrl+D";
    private string? _buildLabel;

    public void UpdateBuildLabel(string label)
    {
        _buildStatusItem.Text = $"Build: {label}";
        _buildLabel = label;
        RefreshTooltip();
    }

    public void UpdateHotkeyLabel(string hotkeyLabel)
    {
        _hotkeyLabel = hotkeyLabel;
        RefreshTooltip();
    }

    private void RefreshTooltip()
    {
        string tip = _buildLabel is null
            ? $"PoB2 Standalone Overlay ({_hotkeyLabel} in PoE2)"
            : $"PoB2 Overlay — {_buildLabel}";
        _notifyIcon.Text = tip.Length > 63 ? tip[..63] : tip;
    }

    public void SetCharacterSyncVisible(bool visible)
    {
        _syncCharacterItem.Visible = visible;
    }

    /// <summary>Shows "Install Update vX..." instead of "Check for Updates..." once a newer version is known.</summary>
    public void SetUpdateAvailable(string? version)
    {
        _checkUpdatesItem.Text = version is null ? "Check for Updates..." : $"Install Update v{version}...";
    }

    public void ShowBalloon(string title, string text, bool isError = false, Action? onClick = null)
    {
        _balloonClickAction = onClick;
        _notifyIcon.ShowBalloonTip(4000, title, text, isError ? ToolTipIcon.Warning : ToolTipIcon.Info);
    }

    public void UpdateQualityChecked(bool is20)
    {
        _quality20Item.Checked = is20;
    }

    public void Dispose()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
    }
}
