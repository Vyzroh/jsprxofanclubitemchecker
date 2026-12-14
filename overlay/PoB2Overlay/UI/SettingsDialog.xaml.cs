using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PoB2Overlay.Builds;
using PoB2Overlay.Native;
using WpfBrush = System.Windows.Media.SolidColorBrush;
using WpfColor = System.Windows.Media.Color;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace PoB2Overlay.UI;

public partial class SettingsDialog : Window
{
    private static readonly WpfBrush ErrorBrush = new(WpfColor.FromRgb(0xFF, 0x94, 0x94));
    private static readonly WpfBrush WarnBrush = new(WpfColor.FromRgb(0xFF, 0xD0, 0x8A));
    private static readonly WpfBrush OkBrush = new(WpfColor.FromRgb(0x8C, 0x90, 0x99));
    private static readonly WpfBrush FrameBrush = new(WpfColor.FromRgb(0x3A, 0x3F, 0x4B));
    private static readonly WpfBrush CaptureBrush = new(WpfColor.FromRgb(0xD4, 0xAF, 0x6A));

    private HotkeyBinding _hotkey;
    private bool _capturing;

    public SettingsDialog(OverlaySettings current)
    {
        InitializeComponent();
        PositiveHexBox.Text = OverlaySettings.NormalizeColor(current.PositiveColor) ?? OverlaySettings.DefaultPositiveColor;
        NegativeHexBox.Text = OverlaySettings.NormalizeColor(current.NegativeColor) ?? OverlaySettings.DefaultNegativeColor;
        _hotkey = HotkeyBinding.FromSettingOrDefault(current.ItemCheckHotkey);
        ShowHotkey();
        CheckForUpdatesBox.IsChecked = current.CheckForUpdates;
        IncludePrereleasesBox.IsChecked = current.IncludePrereleaseUpdates;
        VersionLabel.Text = $"You have version {Updates.AppVersion.Current}. Every release so far is a pre-release, so turning pre-releases off means no updates until a full release is out. Check now with Check for Updates... in the tray menu.";
        Deactivated += (_, _) => StopCapture();
    }

    public string PositiveColor { get; private set; } = OverlaySettings.DefaultPositiveColor;
    public string NegativeColor { get; private set; } = OverlaySettings.DefaultNegativeColor;
    public HotkeyBinding Hotkey => _hotkey;
    public bool CheckForUpdates => CheckForUpdatesBox.IsChecked == true;
    public bool IncludePrereleaseUpdates => IncludePrereleasesBox.IsChecked == true;

    private void ColorHexBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (PositiveSwatch is null || NegativeSwatch is null)
        {
            return;
        }
        UpdateColorPreview();
    }

    private void UpdateColorPreview()
    {
        string? pos = OverlaySettings.NormalizeColor(PositiveHexBox.Text);
        string? neg = OverlaySettings.NormalizeColor(NegativeHexBox.Text);
        if (pos is not null)
        {
            var brush = BrushFromHex(pos);
            PositiveSwatch.Background = brush;
            PreviewPositive.Foreground = brush;
        }
        if (neg is not null)
        {
            var brush = BrushFromHex(neg);
            NegativeSwatch.Background = brush;
            PreviewNegative.Foreground = brush;
        }
        PositiveHexBox.BorderBrush = pos is null ? ErrorBrush : FrameBrush;
        NegativeHexBox.BorderBrush = neg is null ? ErrorBrush : FrameBrush;
        UpdateSaveState();
    }

    private void PositiveSwatch_Click(object sender, RoutedEventArgs e) => PickColor(PositiveHexBox);

    private void NegativeSwatch_Click(object sender, RoutedEventArgs e) => PickColor(NegativeHexBox);

    private void ResetPositive_Click(object sender, RoutedEventArgs e) => PositiveHexBox.Text = OverlaySettings.DefaultPositiveColor;

    private void ResetNegative_Click(object sender, RoutedEventArgs e) => NegativeHexBox.Text = OverlaySettings.DefaultNegativeColor;

    private void PickColor(System.Windows.Controls.TextBox target)
    {
        StopCapture();
        string hex = OverlaySettings.NormalizeColor(target.Text) ?? "#FFFFFF";
        int rgb = Convert.ToInt32(hex[1..], 16);
        using var dialog = new System.Windows.Forms.ColorDialog
        {
            FullOpen = true,
            AnyColor = true,
            Color = System.Drawing.Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF)
        };
        // Owned by this (topmost) window so the picker opens in front of it, not behind.
        var owner = new System.Windows.Forms.NativeWindow();
        owner.AssignHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        System.Windows.Forms.DialogResult result;
        try
        {
            result = dialog.ShowDialog(owner);
        }
        finally
        {
            owner.ReleaseHandle();
        }
        if (result == System.Windows.Forms.DialogResult.OK)
        {
            target.Text = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
        }
    }

    private static WpfBrush BrushFromHex(string hex)
    {
        int rgb = Convert.ToInt32(hex[1..], 16);
        return new WpfBrush(WpfColor.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
    }

    private void ChangeHotkeyBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_capturing)
        {
            StopCapture();
            return;
        }
        _capturing = true;
        ChangeHotkeyBtn.Content = "Cancel";
        HotkeyFrame.BorderBrush = CaptureBrush;
        HotkeyLabel.Text = "Press the new hotkey…";
        HotkeyStatus.Foreground = OkBrush;
        HotkeyStatus.Text = "Press Esc to keep the current hotkey.";
        UpdateSaveState();
    }

    private void ResetHotkey_Click(object sender, RoutedEventArgs e)
    {
        _capturing = false;
        _hotkey = HotkeyBinding.Default;
        ShowHotkey();
    }

    private void StopCapture()
    {
        if (!_capturing)
        {
            return;
        }
        _capturing = false;
        ShowHotkey();
    }

    private void Window_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (!_capturing)
        {
            return;
        }
        e.Handled = true;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            StopCapture();
            return;
        }

        ModifierKeys mods = Keyboard.Modifiers;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            HotkeyLabel.Text = mods.HasFlag(ModifierKeys.Control) ? "Ctrl+…" : "Press the new hotkey…";
            return;
        }

        if ((mods & (ModifierKeys.Alt | ModifierKeys.Shift | ModifierKeys.Windows)) != 0)
        {
            HotkeyStatus.Foreground = ErrorBrush;
            HotkeyStatus.Text = "Only Ctrl can be held with the key. The overlay sends Ctrl+C right after your press, and a held Alt or Shift would turn it into a different game shortcut.";
            return;
        }

        var candidate = new HotkeyBinding(mods.HasFlag(ModifierKeys.Control), KeyInterop.VirtualKeyFromKey(key));
        var check = HotkeyRules.Check(candidate);
        if (check.Level == HotkeyCheckLevel.Error)
        {
            HotkeyLabel.Text = $"{candidate.Label} can't be used. Try another key…";
            HotkeyStatus.Foreground = ErrorBrush;
            HotkeyStatus.Text = check.Message;
            return;
        }

        _capturing = false;
        _hotkey = candidate;
        ShowHotkey();
    }

    private void ShowHotkey()
    {
        ChangeHotkeyBtn.Content = "Change…";
        HotkeyFrame.BorderBrush = FrameBrush;
        HotkeyLabel.Text = _hotkey.Label;
        var check = HotkeyRules.Check(_hotkey);
        HotkeyStatus.Foreground = check.Level switch
        {
            HotkeyCheckLevel.Error => ErrorBrush,
            HotkeyCheckLevel.Warning => WarnBrush,
            _ => OkBrush
        };
        HotkeyStatus.Text = check.Level == HotkeyCheckLevel.Warning ? "Heads up: " + check.Message : check.Message;
        UpdateSaveState();
    }

    private void UpdateSaveState()
    {
        if (SaveBtn is null)
        {
            return;
        }
        bool colorsOk = OverlaySettings.NormalizeColor(PositiveHexBox.Text) is not null
                        && OverlaySettings.NormalizeColor(NegativeHexBox.Text) is not null;
        SaveBtn.IsEnabled = colorsOk && !_capturing;
        StatusLabel.Text = colorsOk ? "" : "Colors must be 6-digit hex, like #33FF77.";
    }

    private void SaveBtn_Click(object sender, RoutedEventArgs e)
    {
        string? pos = OverlaySettings.NormalizeColor(PositiveHexBox.Text);
        string? neg = OverlaySettings.NormalizeColor(NegativeHexBox.Text);
        if (pos is null || neg is null || _capturing || HotkeyRules.Check(_hotkey).Level == HotkeyCheckLevel.Error)
        {
            return;
        }
        PositiveColor = pos;
        NegativeColor = neg;
        DialogResult = true;
    }
}
