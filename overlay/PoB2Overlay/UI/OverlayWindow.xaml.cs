using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using PoB2Overlay.Models;
using PoB2Overlay.Native;

namespace PoB2Overlay.UI;

public partial class OverlayWindow : Window
{
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUNDSMALL = 3;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly ForegroundProcessFilter _foregroundFilter;
    private readonly HotkeyHookService _hotkeyService;
    private readonly DispatcherTimer _foregroundWatchTimer;
    private readonly DispatcherTimer _autoHideTimer;
    private readonly DispatcherTimer _revealFallbackTimer;
    private readonly string _wwwrootPath;
    private readonly TaskCompletionSource _readyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private IntPtr _hwnd;
    private string? _pendingJson;
    private string? _settingsJson;
    private PointInt32 _anchorCursorPx;
    private RectInt32 _anchorWorkAreaPx = new(0, 0, 1920, 1080);
    private double _anchorDpiScale = 1.0;
    private bool _hasAnchor;
    private bool _isVisibleToUser;
    private bool _pendingReveal;
    private bool _allowNonPoeForeground;
    private double _fallbackWidthDip = 780;
    private double _fallbackHeightDip = 560;

    public OverlayWindow(ForegroundProcessFilter foregroundFilter, HotkeyHookService hotkeyService, string wwwrootPath)
    {
        _foregroundFilter = foregroundFilter;
        _hotkeyService = hotkeyService;
        _wwwrootPath = wwwrootPath;

        InitializeComponent();

        _foregroundWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _foregroundWatchTimer.Tick += (_, _) =>
        {
            if (!_isVisibleToUser || SuppressAutoHide || _allowNonPoeForeground) return;
            IntPtr fg = Win32Interop.GetForegroundWindow();
            if (fg != IntPtr.Zero && fg != _hwnd && !_foregroundFilter.IsPoe2Foreground())
            {
                HideOverlay();
            }
        };

        _autoHideTimer = new DispatcherTimer();
        _autoHideTimer.Tick += (_, _) =>
        {
            _autoHideTimer.Stop();
            HideOverlay();
        };

        _revealFallbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
        _revealFallbackTimer.Tick += (_, _) =>
        {
            _revealFallbackTimer.Stop();
            if (_pendingReveal && _isVisibleToUser)
            {
                _pendingReveal = false;
                RepositionAndShow(_fallbackWidthDip, _fallbackHeightDip);
                _foregroundWatchTimer.Start();
            }
        };
    }

    public bool SuppressAutoHide { get; set; }
    public event Action<SetContextRequest>? ContextChangeRequested;
    public event Action<string>? EquipRequested;
    public event Action<bool>? ShowChangedOnlyToggled;
    public event Action? ImportDialogRequested;
    public event Action? SettingsDialogRequested;

    public async Task PreWarmAsync(string userDataFolder)
    {
        Left = -32000;
        Top = -32000;
        Width = 860;
        Height = 680;
        WebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 12, 13, 17);
        Show();

        Directory.CreateDirectory(userDataFolder);
        var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
        await WebView.EnsureCoreWebView2Async(env);
        WebView.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 12, 13, 17);

        WebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
        WebView.CoreWebView2.Settings.AreDevToolsEnabled = false;
        WebView.CoreWebView2.Settings.IsZoomControlEnabled = false;

        WebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
            "overlay.local",
            _wwwrootPath,
            CoreWebView2HostResourceAccessKind.Allow);

        WebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;
        WebView.CoreWebView2.Navigate("https://overlay.local/index.html");

        await _readyTcs.Task;
        HideOverlay();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        long exStyle = Win32Interop.GetWindowLongPtrW(_hwnd, Win32Interop.GWL_EXSTYLE).ToInt64();
        exStyle |= Win32Interop.WS_EX_TOPMOST | Win32Interop.WS_EX_TOOLWINDOW | Win32Interop.WS_EX_NOACTIVATE;
        Win32Interop.SetWindowLongPtrW(_hwnd, Win32Interop.GWL_EXSTYLE, new IntPtr(exStyle));

        try
        {
            int cornerPref = DWMWCP_ROUNDSMALL;
            _ = DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
        }
        catch
        {
            // Ignored on Windows 10 / builds without DWMWA_WINDOW_CORNER_PREFERENCE
        }

        var source = HwndSource.FromHwnd(_hwnd);
        source?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32Interop.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(Win32Interop.MA_NOACTIVATE);
        }
        return IntPtr.Zero;
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            string? type = root.TryGetProperty("type", out var tProp) ? tProp.GetString() : null;

            switch (type)
            {
                case "ready":
                    _readyTcs.TrySetResult();
                    if (_settingsJson is not null)
                    {
                        WebView.CoreWebView2.PostWebMessageAsJson(_settingsJson);
                    }
                    if (_pendingJson is not null)
                    {
                        WebView.CoreWebView2.PostWebMessageAsJson(_pendingJson);
                        _pendingJson = null;
                    }
                    break;
                case "close":
                    HideOverlay();
                    break;
                case "toggle_changed_only":
                    if (root.TryGetProperty("value", out var vProp))
                    {
                        ShowChangedOnlyToggled?.Invoke(vProp.GetBoolean());
                    }
                    break;
                case "open_import_dialog":
                    HideOverlay();
                    ImportDialogRequested?.Invoke();
                    break;
                case "open_settings":
                    HideOverlay();
                    SettingsDialogRequested?.Invoke();
                    break;
                case "set_context":
                    var req = JsonSerializer.Deserialize<SetContextRequest>(e.WebMessageAsJson);
                    if (req is not null)
                    {
                        ContextChangeRequested?.Invoke(req);
                    }
                    break;
                case "equip_item":
                    if (root.TryGetProperty("slotName", out var slotProp) && slotProp.GetString() is { Length: > 0 } slotName)
                    {
                        EquipRequested?.Invoke(slotName);
                    }
                    break;
                case "resize":
                    if ((_isVisibleToUser || _pendingReveal) &&
                        root.TryGetProperty("widthDip", out var wProp) &&
                        root.TryGetProperty("heightDip", out var hProp))
                    {
                        _revealFallbackTimer.Stop();
                        bool wasPending = _pendingReveal;
                        _pendingReveal = false;
                        RepositionAndShow(wProp.GetDouble(), hProp.GetDouble());
                        if (wasPending)
                        {
                            _foregroundWatchTimer.Start();
                        }
                    }
                    break;
            }
        }
        catch
        {
            // Ignore malformed message
        }
    }

    public void CaptureAnchorAtCursor()
    {
        _hasAnchor = OverlayPositioner.TryGetMonitorInfoAtCursor(out _anchorCursorPx, out _anchorWorkAreaPx, out _anchorDpiScale);
    }

    public void ShowEvaluation(
        EvaluateItemResponse evaluation,
        bool showChangedOnly,
        bool uipiWarning,
        bool captureNewAnchor,
        bool allowNonPoeForeground = false,
        string? notice = null,
        string? selectedSlot = null)
    {
        _autoHideTimer.Stop();
        _allowNonPoeForeground = allowNonPoeForeground;
        _hotkeyService.AllowNonPoeDismiss = allowNonPoeForeground;
        if (captureNewAnchor || !_hasAnchor)
        {
            CaptureAnchorAtCursor();
        }
        BeginDeferredReveal(fallbackWidthDip: 780, fallbackHeightDip: 560);
        var envelope = new HostEnvelope("evaluation", Payload: evaluation, ShowChangedOnly: showChangedOnly, UipiWarning: uipiWarning, Notice: notice, SelectedSlot: selectedSlot);
        PostEnvelope(envelope);
    }

    public void ShowToast(string level, string title, string detail, int autoHideMs, bool uipiWarning)
    {
        _autoHideTimer.Stop();
        _allowNonPoeForeground = false;
        _hotkeyService.AllowNonPoeDismiss = false;
        CaptureAnchorAtCursor();
        BeginDeferredReveal(fallbackWidthDip: 340, fallbackHeightDip: 96);
        var envelope = new HostEnvelope("toast", Level: level, Title: title, Detail: detail, AutoHideMs: autoHideMs, UipiWarning: uipiWarning);
        PostEnvelope(envelope);
        if (autoHideMs > 0)
        {
            _autoHideTimer.Interval = TimeSpan.FromMilliseconds(autoHideMs);
            _autoHideTimer.Start();
        }
    }

    public void CycleSlot()
    {
        if (_isVisibleToUser)
        {
            PostEnvelope(new HostEnvelope("cycle_slot"));
        }
    }

    public void NotifyBuildUpdated(BuildMetaDto buildMeta)
    {
        if (_isVisibleToUser)
        {
            PostEnvelope(new HostEnvelope("build_updated", BuildMeta: buildMeta));
        }
    }

    /// <summary>Sends the colors and hotkey label to the page. Kept so a page reload gets them again.</summary>
    public void ApplySettings(string positiveColor, string negativeColor, string hotkeyLabel)
    {
        _settingsJson = JsonSerializer.Serialize(new HostEnvelope(
            "settings",
            PositiveColor: positiveColor,
            NegativeColor: negativeColor,
            HotkeyLabel: hotkeyLabel));
        if (_readyTcs.Task.IsCompleted && WebView.CoreWebView2 is not null)
        {
            WebView.CoreWebView2.PostWebMessageAsJson(_settingsJson);
        }
    }

    public void HideOverlay()
    {
        _autoHideTimer.Stop();
        _revealFallbackTimer.Stop();
        _foregroundWatchTimer.Stop();
        _pendingReveal = false;
        _isVisibleToUser = false;
        _allowNonPoeForeground = false;
        _hotkeyService.AllowNonPoeDismiss = false;
        _hotkeyService.UpdateOverlayVisibility(false, default);
        if (_hwnd != IntPtr.Zero)
        {
            Win32Interop.ShowWindow(_hwnd, Win32Interop.SW_HIDE);
        }
        else
        {
            Hide();
        }
    }

    private void BeginDeferredReveal(double fallbackWidthDip, double fallbackHeightDip)
    {
        _revealFallbackTimer.Stop();
        _isVisibleToUser = true;
        _pendingReveal = true;
        _fallbackWidthDip = fallbackWidthDip;
        _fallbackHeightDip = fallbackHeightDip;
        _revealFallbackTimer.Start();
    }

    private void RepositionAndShow(double widthDip, double heightDip)
    {
        double scale = _anchorDpiScale > 0 ? _anchorDpiScale : 1.0;
        int wPx = Math.Clamp((int)Math.Ceiling(widthDip * scale), 300, 1280);
        int hPx = Math.Clamp((int)Math.Ceiling(heightDip * scale), 72, 1000);
        var bounds = OverlayPositioner.CalculateBounds(_anchorCursorPx, new SizeInt32(wPx, hPx), _anchorWorkAreaPx);

        if (_hwnd != IntPtr.Zero)
        {
            Win32Interop.SetWindowPos(
                _hwnd,
                Win32Interop.HWND_TOPMOST,
                bounds.Left,
                bounds.Top,
                bounds.Width,
                bounds.Height,
                Win32Interop.SWP_NOACTIVATE | Win32Interop.SWP_SHOWWINDOW);
            _hotkeyService.UpdateOverlayVisibility(true, bounds);
        }
    }

    private void PostEnvelope(HostEnvelope envelope)
    {
        string json = JsonSerializer.Serialize(envelope);
        if (_readyTcs.Task.IsCompleted && WebView.CoreWebView2 is not null)
        {
            WebView.CoreWebView2.PostWebMessageAsJson(json);
        }
        else
        {
            _pendingJson = json;
        }
    }
}
