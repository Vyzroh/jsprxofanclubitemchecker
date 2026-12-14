using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using PoB2Overlay.Builds;
using PoB2Overlay.Engine;
using PoB2Overlay.Models;
using PoB2Overlay.Native;
using PoB2Overlay.PoeApi;
using PoB2Overlay.UI;
using PoB2Overlay.Updates;

namespace PoB2Overlay;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private LuaEngineWorker? _luaWorker;
    private BuildLibraryService? _buildLibrary;
    private HotkeyHookService? _hotkeyService;
    private TrayController? _trayController;
    private OverlayWindow? _overlayWindow;
    private SettingsStore? _settingsStore;
    private ForegroundProcessFilter? _foregroundFilter;
    private ClipboardCaptureService? _clipboardService;
    private SettingsDialog? _settingsDialog;
    private EvaluateItemResponse? _lastEvaluation;
    private string? _lastItemRaw;
    private readonly SemaphoreSlim _itemCheckGate = new(1, 1);
    private HttpClient? _poeHttp;
    private PoeOAuthService? _poeAuth;
    private PoeApiClient? _poeApi;
    private DispatcherTimer? _characterSyncTimer;
    private static readonly TimeSpan CharacterSyncInterval = TimeSpan.FromMinutes(15);
    private HttpClient? _updateHttp;
    private UpdateService? _updateService;
    private UpdateInfo? _pendingUpdate;
    private bool _updateDialogOpen;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Contains(UpdateInstaller.ApplyArg))
        {
            int applyCode = UpdateInstaller.RunApply(e.Args, msg => System.Windows.MessageBox.Show(
                msg, "PoB2 Overlay Update", MessageBoxButton.OK, MessageBoxImage.Error));
            Shutdown(applyCode);
            return;
        }

        int selfTestIdx = Array.IndexOf(e.Args, "--headless-self-test");
        if (selfTestIdx >= 0)
        {
            string? logPath = selfTestIdx + 1 < e.Args.Length ? e.Args[selfTestIdx + 1] : null;
            int code = await RunHeadlessSelfTestAsync(logPath);
            Shutdown(code);
            return;
        }

        _singleInstanceMutex = new Mutex(true, @"Local\PoB2StandaloneOverlay", out bool createdNew);
        if (!createdNew)
        {
            System.Windows.MessageBox.Show(
                "PoB2 Standalone Overlay is already running in the system tray.",
                "PoB2 Overlay",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        if (!IsWebView2Available())
        {
            System.Windows.MessageBox.Show(
                "Microsoft Edge WebView2 Runtime is required to display the overlay.\n\nDownload Evergreen Bootstrapper from:\nhttps://developer.microsoft.com/microsoft-edge/webview2/",
                "PoB2 Overlay — WebView2 Missing",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            Shutdown(1);
            return;
        }

        try
        {
            _settingsStore = new SettingsStore();
            var settings = _settingsStore.Load();

            var paths = PathResolver.Resolve(settings.Pob2RootPath, AppContext.BaseDirectory);
            _luaWorker = new LuaEngineWorker(paths);
            _buildLibrary = new BuildLibraryService(_luaWorker, _settingsStore, new BuildImporter());

            var poeConfig = PoeApiConfig.Resolve(settings);
            if (poeConfig.IsConfigured)
            {
                _poeHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                _poeAuth = new PoeOAuthService(poeConfig, new PoeTokenStore(_settingsStore.StorageDir), _poeHttp);
                _poeApi = new PoeApiClient(_poeAuth, _poeHttp);
                _buildLibrary.PoeApi = _poeApi;
            }

            _foregroundFilter = new ForegroundProcessFilter(settings.AllowlistedProcesses);
            _hotkeyService = new HotkeyHookService(_foregroundFilter)
            {
                Binding = HotkeyBinding.FromSettingOrDefault(settings.ItemCheckHotkey)
            };
            _clipboardService = new ClipboardCaptureService(new Win32ClipboardBackend());

            string wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            _overlayWindow = new OverlayWindow(_foregroundFilter, _hotkeyService, wwwroot);

            _trayController = new TrayController(
                string.Equals(settings.QualityMode, "normalise20", StringComparison.OrdinalIgnoreCase),
                settings.RestoreClipboard,
                settings.FollowLatestLocalBuild);

            WireEvents();
            ApplyOverlaySettings(settings);

            await _luaWorker.PingAsync();
            var initialBuild = await _buildLibrary.LoadInitialOrMostRecentBuildAsync();
            if (initialBuild?.BuildMeta is not null)
            {
                _trayController.UpdateBuildLabel(initialBuild.BuildMeta.BuildName);
            }

            string webViewCache = Path.Combine(_settingsStore.StorageDir, "WebView2Cache");
            await _overlayWindow.PreWarmAsync(webViewCache);

            _hotkeyService.Start();
            StartCharacterSync();
            StartUpdates(settings, justUpdated: e.Args.Contains(UpdateInstaller.UpdatedArg));
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
                $"Failed to start PoB2 Standalone Overlay:\n{ex.Message}",
                "PoB2 Overlay Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void WireEvents()
    {
        if (_hotkeyService is null || _overlayWindow is null || _trayController is null || _buildLibrary is null || _luaWorker is null || _settingsStore is null)
        {
            return;
        }

        _hotkeyService.ItemCheckTriggered += () => Dispatcher.InvokeAsync(HandleItemCheckAsync);
        _hotkeyService.DismissTriggered += () => Dispatcher.InvokeAsync(() => _overlayWindow.HideOverlay());
        _hotkeyService.OutsideClickTriggered += () => Dispatcher.InvokeAsync(() => _overlayWindow.HideOverlay());
        _hotkeyService.CycleSlotTriggered += () => Dispatcher.InvokeAsync(() => _overlayWindow.CycleSlot());

        _overlayWindow.ContextChangeRequested += req => Dispatcher.InvokeAsync(() => HandleContextChangeAsync(req));
        _overlayWindow.EquipRequested += slotName => Dispatcher.InvokeAsync(() => HandleEquipAsync(slotName));
        _overlayWindow.ShowChangedOnlyToggled += val =>
        {
            var s = _settingsStore.Load();
            s.ShowChangedStatsOnly = val;
            _settingsStore.Save(s);
        };
        _overlayWindow.ImportDialogRequested += () => Dispatcher.InvokeAsync(OpenImportDialog);
        _overlayWindow.SettingsDialogRequested += () => Dispatcher.InvokeAsync(OpenSettingsDialog);

        _buildLibrary.BuildReloaded += reloaded =>
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (reloaded.BuildMeta is not null)
                {
                    _trayController.UpdateBuildLabel(reloaded.BuildMeta.BuildName);
                    _overlayWindow.NotifyBuildUpdated(reloaded.BuildMeta);
                }
            });
        };

        _trayController.ImportBuildRequested += () => Dispatcher.InvokeAsync(OpenImportDialog);
        _trayController.ReloadBuildRequested += () => Dispatcher.InvokeAsync(async () =>
        {
            var reloaded = await _buildLibrary.LoadInitialOrMostRecentBuildAsync();
            if (reloaded?.BuildMeta is not null)
            {
                _trayController.UpdateBuildLabel(reloaded.BuildMeta.BuildName);
            }
        });
        _trayController.ShowLastEvaluationRequested += () => Dispatcher.InvokeAsync(() =>
        {
            if (_lastEvaluation is not null)
            {
                var s = _settingsStore.Load();
                _overlayWindow.ShowEvaluation(
                    _lastEvaluation,
                    s.ShowChangedStatsOnly,
                    uipiWarning: false,
                    captureNewAnchor: true,
                    allowNonPoeForeground: true);
            }
        });
        _trayController.QualityModeToggled += is20 => Dispatcher.InvokeAsync(() =>
            HandleContextChangeAsync(new SetContextRequest(QualityMode: is20 ? "normalise20" : "actual")));
        _trayController.RestoreClipboardToggled += restore =>
        {
            var s = _settingsStore.Load();
            s.RestoreClipboard = restore;
            _settingsStore.Save(s);
        };
        _trayController.SyncCharacterRequested += () => Dispatcher.InvokeAsync(() => SyncCharacterAsync(TimeSpan.Zero, userInitiated: true));
        _trayController.FollowLatestToggled += follow =>
        {
            var s = _settingsStore.Load();
            s.FollowLatestLocalBuild = follow;
            _settingsStore.Save(s);
        };
        _trayController.SettingsRequested += () => Dispatcher.InvokeAsync(OpenSettingsDialog);
        _trayController.CheckForUpdatesRequested += () => Dispatcher.InvokeAsync(() => CheckForUpdatesAsync(userInitiated: true));
        _trayController.ExitRequested += () => Shutdown(0);
    }

    private async Task HandleItemCheckAsync()
    {
        if (_clipboardService is null || _luaWorker is null || _overlayWindow is null || _settingsStore is null || _foregroundFilter is null)
        {
            return;
        }

        if (!_itemCheckGate.Wait(0))
        {
            return;
        }

        try
        {
            IntPtr fg = Win32Interop.GetForegroundWindow();
            bool uipiWarn = false;

            _overlayWindow.CaptureAnchorAtCursor();
            var settings = _settingsStore.Load();

            var capture = await _clipboardService.CaptureHoveredItemAsync(settings.RestoreClipboard);
            if (capture.Status == ClipboardCaptureStatus.NoItemHovered)
            {
                // Only probe the game's elevation when capture failed, to explain a UIPI block.
                uipiWarn = _foregroundFilter.IsTargetElevatedWhileCurrentProcessIsNot(fg);
                _overlayWindow.ShowToast("info", "No item hovered", $"Move cursor over an item in PoE2 and press {_hotkeyService?.Binding.Label ?? HotkeyBinding.DefaultText}.", 1200, uipiWarn);
                return;
            }
            if (capture.Status == ClipboardCaptureStatus.ClipboardLocked || string.IsNullOrWhiteSpace(capture.RawItemText))
            {
                _overlayWindow.ShowToast("warn", "Clipboard busy", "Another clipboard tool locked the clipboard. Try again.", 1800, uipiWarn);
                return;
            }
            if (capture.Status == ClipboardCaptureStatus.NonItemText)
            {
                _overlayWindow.ShowToast("info", "Not a PoE2 item", "Clipboard did not contain a Path of Exile 2 item.", 1400, uipiWarn);
                return;
            }

            var eval = await _luaWorker.EvaluateItemAsync(capture.RawItemText, settings.QualityMode, equippedQualityMode: settings.EquippedQualityMode);
            if (!eval.Ok)
            {
                _overlayWindow.ShowToast("error", "Evaluation error", eval.Error ?? "Unknown PoB2 calculation error", 2500, uipiWarn);
                return;
            }

            _lastEvaluation = eval;
            _lastItemRaw = capture.RawItemText;
            _overlayWindow.ShowEvaluation(eval, settings.ShowChangedStatsOnly, uipiWarn, captureNewAnchor: false, allowNonPoeForeground: false);
        }
        finally
        {
            _itemCheckGate.Release();
        }
    }

    private async Task HandleEquipAsync(string slotName)
    {
        if (_buildLibrary is null || _overlayWindow is null || _settingsStore is null || string.IsNullOrWhiteSpace(_lastItemRaw))
        {
            return;
        }
        if (!_itemCheckGate.Wait(0))
        {
            return;
        }

        try
        {
            var result = await _buildLibrary.EquipItemAsync(_lastItemRaw, slotName);
            if (!result.Ok || result.Evaluation is null)
            {
                _overlayWindow.ShowToast("error", "Could not equip item", result.Error ?? "Unknown PoB2 error", 3000, false);
                return;
            }

            _lastEvaluation = result.Evaluation;
            string notice = $"Equipped {result.ItemName} in {result.SlotLabel}."
                + (result.AlsoEquipped is null ? "" : $" Also put back your quiver: {result.AlsoEquipped}.");
            _overlayWindow.ShowEvaluation(
                result.Evaluation,
                _settingsStore.Load().ShowChangedStatsOnly,
                uipiWarning: false,
                captureNewAnchor: false,
                notice: notice,
                selectedSlot: result.SlotName);
        }
        catch (Exception ex)
        {
            _overlayWindow.ShowToast("error", "Could not equip item", ex.Message, 3000, false);
        }
        finally
        {
            _itemCheckGate.Release();
        }
    }

    private async Task HandleContextChangeAsync(SetContextRequest req)
    {
        if (_luaWorker is null || _settingsStore is null || _buildLibrary is null || _overlayWindow is null || _trayController is null)
        {
            return;
        }

        var settings = _settingsStore.Load();
        if (req.QualityMode is "actual" or "normalise20")
        {
            settings.QualityMode = req.QualityMode;
            _settingsStore.Save(settings);
            _trayController.UpdateQualityChecked(req.QualityMode == "normalise20");
        }
        if (req.EquippedQualityMode is "actual" or "normalise20")
        {
            settings.EquippedQualityMode = req.EquippedQualityMode;
            _settingsStore.Save(settings);
        }

        if (req.LoadoutIndex is int loIdx && !string.IsNullOrEmpty(_buildLibrary.ActiveBuildKey))
        {
            _settingsStore.SetSavedLoadout(_buildLibrary.ActiveBuildKey, loIdx);
        }

        var updated = await _luaWorker.SetContextAsync(req);
        if (updated.Ok && updated.Evaluation is not null)
        {
            _lastEvaluation = updated.Evaluation;
            _overlayWindow.ShowEvaluation(updated.Evaluation, settings.ShowChangedStatsOnly, false, captureNewAnchor: false);
        }
    }

    private void OpenImportDialog()
    {
        if (_buildLibrary is null || _overlayWindow is null || _trayController is null)
        {
            return;
        }

        _overlayWindow.SuppressAutoHide = true;
        try
        {
            var dlg = new ImportDialog(_buildLibrary, _poeAuth, _poeApi);
            KeepAboveGame(dlg);
            if (dlg.ShowDialog() == true && dlg.LoadedBuild?.BuildMeta is not null)
            {
                _trayController.UpdateBuildLabel(dlg.LoadedBuild.BuildMeta.BuildName);
                _overlayWindow.NotifyBuildUpdated(dlg.LoadedBuild.BuildMeta);
            }
            _trayController.SetCharacterSyncVisible(_poeApi is not null && _buildLibrary.IsPoeCharacterActive);
        }
        finally
        {
            _overlayWindow.SuppressAutoHide = false;
        }
    }

    private void OpenSettingsDialog()
    {
        if (_settingsStore is null || _overlayWindow is null || _hotkeyService is null)
        {
            return;
        }

        // Already open (for example behind another window): bring it back instead of opening a second one.
        if (_settingsDialog is not null)
        {
            _settingsDialog.Activate();
            return;
        }

        _overlayWindow.SuppressAutoHide = true;
        try
        {
            var dlg = new SettingsDialog(_settingsStore.Load());
            KeepAboveGame(dlg);
            _settingsDialog = dlg;
            bool saved;
            try
            {
                saved = dlg.ShowDialog() == true;
            }
            finally
            {
                _settingsDialog = null;
            }
            if (!saved)
            {
                return;
            }

            var settings = _settingsStore.Load();
            settings.PositiveColor = dlg.PositiveColor;
            settings.NegativeColor = dlg.NegativeColor;
            settings.ItemCheckHotkey = dlg.Hotkey.Label;
            settings.CheckForUpdates = dlg.CheckForUpdates;
            settings.IncludePrereleaseUpdates = dlg.IncludePrereleaseUpdates;
            _settingsStore.Save(settings);
            _hotkeyService.Binding = dlg.Hotkey;
            ApplyOverlaySettings(settings);
        }
        catch (Exception ex)
        {
            _trayController?.ShowBalloon("Settings failed", ex.Message, isError: true);
        }
        finally
        {
            _overlayWindow.SuppressAutoHide = false;
        }
    }

    /// <summary>
    /// Dialogs opened from a click in the overlay start out behind the game: the click lands in the
    /// WebView2 process, so Windows doesn't let this process take the foreground. Keeping the dialog
    /// topmost shows it over the game anyway, and one click on it gives it focus.
    /// </summary>
    private static void KeepAboveGame(Window dialog)
    {
        dialog.Topmost = true;
        dialog.Loaded += (_, _) => dialog.Activate();
    }

    private void ApplyOverlaySettings(OverlaySettings settings)
    {
        string hotkeyLabel = HotkeyBinding.FromSettingOrDefault(settings.ItemCheckHotkey).Label;
        _overlayWindow?.ApplySettings(settings.PositiveColor, settings.NegativeColor, hotkeyLabel);
        _trayController?.UpdateHotkeyLabel(hotkeyLabel);
    }

    private void StartUpdates(OverlaySettings settings, bool justUpdated)
    {
        if (_settingsStore is null || _trayController is null)
        {
            return;
        }

        // The download itself can take minutes; update checks use their own shorter timeout.
        _updateHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _updateService = new UpdateService(_updateHttp, Path.Combine(_settingsStore.StorageDir, "updates"));
        var service = _updateService;

        if (justUpdated)
        {
            _trayController.ShowBalloon("PoB2 Overlay updated", $"You're now on version {service.CurrentVersion}.");
        }

        _ = Task.Run(async () =>
        {
            service.CleanUpOldDownloads();
            if (settings.CheckForUpdates)
            {
                // Let startup and the first item checks go first.
                await Task.Delay(TimeSpan.FromSeconds(10));
                await Dispatcher.InvokeAsync(() => CheckForUpdatesAsync(userInitiated: false)).Task.Unwrap();
            }
        });
    }

    private async Task CheckForUpdatesAsync(bool userInitiated)
    {
        if (_updateService is null || _settingsStore is null || _trayController is null)
        {
            return;
        }
        if (userInitiated && _pendingUpdate is not null)
        {
            OpenUpdateDialog(_pendingUpdate);
            return;
        }

        var settings = _settingsStore.Load();
        UpdateInfo? update;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            update = await _updateService.CheckAsync(settings.IncludePrereleaseUpdates, cts.Token);
        }
        catch (Exception ex)
        {
            if (userInitiated)
            {
                string why = ex is UpdateException ? ex.Message : "GitHub could not be reached.";
                _trayController.ShowBalloon("Update check failed", why, isError: true);
            }
            return;
        }

        if (update is null)
        {
            if (userInitiated)
            {
                _trayController.ShowBalloon("No update", $"Version {_updateService.CurrentVersion} is the newest"
                    + (settings.IncludePrereleaseUpdates ? "." : " full release. Pre-releases are turned off in Settings."));
            }
            return;
        }
        if (!userInitiated && string.Equals(settings.SkippedUpdateVersion, update.Version.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _pendingUpdate = update;
        _trayController.SetUpdateAvailable(update.Version.ToString());
        if (userInitiated)
        {
            OpenUpdateDialog(update);
        }
        else
        {
            // A balloon instead of a window, so a check never takes focus from the game.
            _trayController.ShowBalloon(
                $"Update available: version {update.Version}",
                "Click here, or use Install Update in the tray menu, to see what's new.",
                onClick: () => Dispatcher.InvokeAsync(() => OpenUpdateDialog(update)));
        }
    }

    private void OpenUpdateDialog(UpdateInfo update)
    {
        if (_updateService is null || _settingsStore is null || _trayController is null || _overlayWindow is null || _updateDialogOpen)
        {
            return;
        }

        _updateDialogOpen = true;
        _overlayWindow.SuppressAutoHide = true;
        try
        {
            var dlg = new UpdateDialog(_updateService, update, AppContext.BaseDirectory);
            KeepAboveGame(dlg);
            dlg.ShowDialog();
            switch (dlg.Outcome)
            {
                case UpdateDialogOutcome.Skip:
                    var s = _settingsStore.Load();
                    s.SkippedUpdateVersion = update.Version.ToString();
                    _settingsStore.Save(s);
                    _pendingUpdate = null;
                    _trayController.SetUpdateAvailable(null);
                    break;

                case UpdateDialogOutcome.ReadyToInstall when dlg.StagedDir is not null:
                    try
                    {
                        UpdateInstaller.LaunchApply(dlg.StagedDir, AppContext.BaseDirectory);
                    }
                    catch (Exception ex)
                    {
                        System.Windows.MessageBox.Show(
                            $"The update could not be started:\n{ex.Message}",
                            "PoB2 Overlay Update",
                            MessageBoxButton.OK,
                            MessageBoxImage.Error);
                        return;
                    }
                    Shutdown(0);
                    break;
            }
        }
        finally
        {
            _updateDialogOpen = false;
            _overlayWindow.SuppressAutoHide = false;
        }
    }

    private void StartCharacterSync()
    {
        if (_poeApi is null || _buildLibrary is null || _trayController is null)
        {
            return;
        }

        _trayController.SetCharacterSyncVisible(_buildLibrary.IsPoeCharacterActive);
        _characterSyncTimer = new DispatcherTimer { Interval = CharacterSyncInterval };
        _characterSyncTimer.Tick += async (_, _) => await SyncCharacterAsync(CharacterSyncInterval - TimeSpan.FromMinutes(1), userInitiated: false);
        _characterSyncTimer.Start();

        // Refresh the imported character once at startup (the cached copy is already loaded).
        _ = Dispatcher.InvokeAsync(() => SyncCharacterAsync(TimeSpan.FromMinutes(2), userInitiated: false));
    }

    private async Task SyncCharacterAsync(TimeSpan minAge, bool userInitiated)
    {
        if (_buildLibrary is null || _trayController is null || _poeAuth is null)
        {
            return;
        }

        if (!_poeAuth.IsSignedIn)
        {
            if (userInitiated)
            {
                OpenImportDialog();
            }
            return;
        }

        try
        {
            // BuildReloaded updates the tray label and overlay header.
            var result = await _buildLibrary.SyncActivePoeCharacterAsync(minAge);
            if (userInitiated && result?.BuildMeta is not null)
            {
                _trayController.ShowBalloon("Character synced", $"{result.BuildMeta.BuildName} is up to date.");
            }
        }
        catch (Exception ex)
        {
            if (userInitiated || ex is PoeNotSignedInException)
            {
                _trayController.ShowBalloon("Character sync failed", ex.Message, isError: true);
            }
        }
    }

    private static bool IsWebView2Available()
    {
        try
        {
            string ver = CoreWebView2Environment.GetAvailableBrowserVersionString();
            return !string.IsNullOrWhiteSpace(ver);
        }
        catch
        {
            return false;
        }
    }

    private static async Task<int> RunHeadlessSelfTestAsync(string? logPath)
    {
        try
        {
            var paths = PathResolver.Resolve(null, AppContext.BaseDirectory);
            await using var worker = new LuaEngineWorker(paths);
            var ping = await worker.PingAsync();
            if (!ping.Ok)
            {
                WriteLog(logPath, $"FAIL: ping error: {ping.Error}");
                return 1;
            }

            var eval = await worker.EvaluateItemAsync(
                "Item Class: Rings\nRarity: RARE\nSelf Test Ring\nRuby Ring\n+75 to maximum Life\n+25% to Fire Resistance",
                "actual");
            if (!eval.Ok || eval.Kind != "equippable" || (eval.Candidates?.Count ?? 0) == 0)
            {
                WriteLog(logPath, $"FAIL: evaluate_item ok={eval.Ok} kind={eval.Kind} err={eval.Error}");
                return 1;
            }

            WriteLog(logPath, $"SELF_TEST_OK version={ping.Version} tree={ping.TreeVersion} candidates={eval.Candidates!.Count}");
            return 0;
        }
        catch (Exception ex)
        {
            WriteLog(logPath, $"FAIL: {ex}");
            return 1;
        }
    }

    private static void WriteLog(string? logPath, string message)
    {
        Console.WriteLine(message);
        if (!string.IsNullOrWhiteSpace(logPath))
        {
            string? dir = Path.GetDirectoryName(Path.GetFullPath(logPath));
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(logPath, message + Environment.NewLine);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _characterSyncTimer?.Stop();
        _hotkeyService?.Dispose();
        _trayController?.Dispose();
        _poeHttp?.Dispose();
        _updateHttp?.Dispose();
        _buildLibrary?.Dispose();
        _luaWorker?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _itemCheckGate.Dispose();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
