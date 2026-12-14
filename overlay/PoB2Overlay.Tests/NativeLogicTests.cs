using PoB2Overlay.Native;
using Xunit;

namespace PoB2Overlay.Tests;

public sealed class NativeLogicTests
{
    private sealed class FakeClipboardBackend : IClipboardBackend
    {
        private uint _seq = 100;
        private string? _text;
        private readonly Queue<bool> _readOutcomes = new();

        public bool CtrlPhysicallyDown { get; set; } = true;
        public int VcTapCalls { get; private set; }
        public int FullCtrlCCalls { get; private set; }
        public int SetTextCalls { get; private set; }
        public string? OnSendVcTapSetClipboardText { get; set; }

        public FakeClipboardBackend(string? initialText = null)
        {
            _text = initialText;
        }

        public void QueueReadFailures(int failCount)
        {
            for (int i = 0; i < failCount; i++) _readOutcomes.Enqueue(false);
        }

        public string? CurrentText => _text;

        public uint GetSequenceNumber() => _seq;

        public bool TryGetText(out string? text)
        {
            if (_readOutcomes.Count > 0 && !_readOutcomes.Dequeue())
            {
                text = null;
                return false;
            }
            text = _text;
            return true;
        }

        public bool TrySetText(string text)
        {
            SetTextCalls++;
            _text = text;
            _seq++;
            return true;
        }

        public bool IsCtrlPhysicallyDown() => CtrlPhysicallyDown;

        public void SendVcTap()
        {
            VcTapCalls++;
            if (OnSendVcTapSetClipboardText is not null)
            {
                _text = OnSendVcTapSetClipboardText;
                _seq++;
            }
        }

        public void SendFullCtrlC()
        {
            FullCtrlCCalls++;
            if (OnSendVcTapSetClipboardText is not null)
            {
                _text = OnSendVcTapSetClipboardText;
                _seq++;
            }
        }
    }

    [Theory]
    [InlineData("PathOfExileSteam.exe", "POEWindowClass", true)]
    [InlineData("PathOfExile2.exe", "OtherClass", true)]
    [InlineData("unknown.exe", "POEWindowClass", true)]
    [InlineData("chrome.exe", "Chrome_WidgetWin_1", false)]
    [InlineData("msedge.exe", "Chrome_WidgetWin_1", false)]
    [InlineData("explorer.exe", "CabinetWClass", false)]
    public void ForegroundFilter_MatchesAllowlistedPoe2ExesAndWindowClass_RejectsBrowsers(
        string processName, string windowClass, bool expected)
    {
        var filter = new ForegroundProcessFilter();
        Assert.Equal(expected, filter.IsPoe2Window(new IntPtr(1234), processName, windowClass));
    }

    [Fact]
    public async Task ClipboardCaptureService_SendsOnlyVkCTap_WhenCtrlHeld_AndRestoresPriorNonItemText()
    {
        const string priorUrl = "https://github.com/my-link";
        const string copiedItem = "Item Class: Rings\nRarity: RARE\nDoom Band\nRuby Ring\n+75 to maximum Life";
        var backend = new FakeClipboardBackend(priorUrl)
        {
            CtrlPhysicallyDown = true,
            OnSendVcTapSetClipboardText = copiedItem
        };
        var service = new ClipboardCaptureService(backend);

        var result = await service.CaptureHoveredItemAsync(restorePriorClipboard: true);

        Assert.Equal(ClipboardCaptureStatus.CapturedItem, result.Status);
        Assert.Equal(copiedItem, result.RawItemText);
        Assert.Equal(1, backend.VcTapCalls);
        Assert.Equal(0, backend.FullCtrlCCalls);
        Assert.Equal(priorUrl, backend.CurrentText);
        Assert.Equal(1, backend.SetTextCalls);
    }

    [Fact]
    public async Task ClipboardCaptureService_ReturnsNoItemHovered_WhenSequenceUnchanged()
    {
        const string staleItem = "Item Class: Rings\nRarity: RARE\nStale Ring\nRuby Ring";
        var backend = new FakeClipboardBackend(staleItem)
        {
            CtrlPhysicallyDown = true,
            OnSendVcTapSetClipboardText = null
        };
        var service = new ClipboardCaptureService(backend);

        var result = await service.CaptureHoveredItemAsync(restorePriorClipboard: true);

        Assert.Equal(ClipboardCaptureStatus.NoItemHovered, result.Status);
        Assert.Null(result.RawItemText);
    }

    [Fact]
    public async Task ClipboardCaptureService_SkipsSnapshotRestore_WhenPriorTextExceeds64KBOrIsPoEItem()
    {
        string hugeLog = new string('A', 70_000);
        const string copiedItem = "Item Class: Rings\nRarity: RARE\nDoom Band\nRuby Ring";
        var hugeBackend = new FakeClipboardBackend(hugeLog)
        {
            OnSendVcTapSetClipboardText = copiedItem
        };
        var hugeService = new ClipboardCaptureService(hugeBackend);
        var hugeResult = await hugeService.CaptureHoveredItemAsync(restorePriorClipboard: true);
        Assert.Equal(ClipboardCaptureStatus.CapturedItem, hugeResult.Status);
        Assert.Equal(0, hugeBackend.SetTextCalls);

        const string priorItem = "Item Class: Boots\nRarity: RARE\nOld Boots\nPious Leggings";
        var itemBackend = new FakeClipboardBackend(priorItem)
        {
            OnSendVcTapSetClipboardText = copiedItem
        };
        var itemService = new ClipboardCaptureService(itemBackend);
        var itemResult = await itemService.CaptureHoveredItemAsync(restorePriorClipboard: true);
        Assert.Equal(ClipboardCaptureStatus.CapturedItem, itemResult.Status);
        Assert.Equal(0, itemBackend.SetTextCalls);
    }

    [Fact]
    public async Task ClipboardCaptureService_RetriesClipboardRead_OnTransientLock()
    {
        const string copiedItem = "Item Class: Rings\nRarity: RARE\nDoom Band\nRuby Ring";
        var backend = new FakeClipboardBackend("hello")
        {
            OnSendVcTapSetClipboardText = copiedItem
        };
        backend.QueueReadFailures(2);
        var service = new ClipboardCaptureService(backend);

        var result = await service.CaptureHoveredItemAsync(restorePriorClipboard: false);

        Assert.Equal(ClipboardCaptureStatus.CapturedItem, result.Status);
        Assert.Equal(copiedItem, result.RawItemText);
    }

    [Fact]
    public void OverlayPositioner_PlacesRightOfCursor_FlipsLeftNearRightEdge_AndClampsToWorkArea()
    {
        var workArea = new RectInt32(0, 0, 2560, 1440);
        var size = new SizeInt32(820, 620);

        var center = OverlayPositioner.CalculateBounds(new PointInt32(600, 300), size, workArea);
        Assert.Equal(624, center.Left);
        Assert.True(center.Right <= workArea.Right - 12);

        var rightEdge = OverlayPositioner.CalculateBounds(new PointInt32(2500, 1380), size, workArea);
        Assert.True(rightEdge.Left < 2500 - size.Width);
        Assert.True(rightEdge.Right <= workArea.Right - 12);
        Assert.True(rightEdge.Bottom <= workArea.Bottom - 12);
        Assert.True(rightEdge.Top >= workArea.Top + 12);

        var secondaryMonitor = new RectInt32(-1920, 0, 0, 1080);
        var leftMon = OverlayPositioner.CalculateBounds(new PointInt32(-100, 900), size, secondaryMonitor);
        Assert.True(leftMon.Left >= secondaryMonitor.Left + 12);
        Assert.True(leftMon.Right <= secondaryMonitor.Right - 12);
        Assert.True(leftMon.Bottom <= secondaryMonitor.Bottom - 12);
    }

    [Fact]
    public void HotkeyHookService_SuppressesCtrlDAutoRepeat_UntilKeyUp_AndSupportsNonPoeDismiss()
    {
        using var hook = new HotkeyHookService(new ForegroundProcessFilter());

        // First physical Ctrl+D press triggers evaluation and suppresses key
        Assert.True(hook.ProcessHotkeyTransition(isKeyDown: true, ctrlDown: true, altDown: false, shiftDown: false, winDown: false, isPoe2Foreground: true, out bool trigger1));
        Assert.True(trigger1);

        // Held Ctrl+D auto-repeat presses still suppress key in PoE2, but do NOT trigger duplicate clipboard captures
        Assert.True(hook.ProcessHotkeyTransition(isKeyDown: true, ctrlDown: true, altDown: false, shiftDown: false, winDown: false, isPoe2Foreground: true, out bool triggerRepeat));
        Assert.False(triggerRepeat);

        // Releasing D resets the latch so the next Ctrl+D triggers cleanly
        Assert.False(hook.ProcessHotkeyTransition(isKeyDown: false, ctrlDown: true, altDown: false, shiftDown: false, winDown: false, isPoe2Foreground: true, out bool triggerUp));
        Assert.False(triggerUp);
        Assert.True(hook.ProcessHotkeyTransition(isKeyDown: true, ctrlDown: true, altDown: false, shiftDown: false, winDown: false, isPoe2Foreground: true, out bool triggerNext));
        Assert.True(triggerNext);

        // Escape dismiss works outside PoE2 when opened via tray "Show Last Item Check"
        hook.UpdateOverlayVisibility(true, new RectInt32(100, 100, 500, 400));
        try
        {
            hook.AllowNonPoeDismiss = false;
            Assert.False(hook.ShouldHandleOverlayEscape(ctrlDown: false, altDown: false, winDown: false, isPoe2Foreground: false));
            Assert.True(hook.ShouldHandleOverlayEscape(ctrlDown: false, altDown: false, winDown: false, isPoe2Foreground: true));

            hook.AllowNonPoeDismiss = true;
            Assert.True(hook.ShouldHandleOverlayEscape(ctrlDown: false, altDown: false, winDown: false, isPoe2Foreground: false));
        }
        finally
        {
            hook.UpdateOverlayVisibility(false, default);
        }
    }
    [Fact]
    public void HotkeyHookService_RemappedHotkey_TriggersOncePerPress_AndIgnoresOldCtrlD()
    {
        using var hook = new HotkeyHookService(new ForegroundProcessFilter());
        Assert.Equal(HotkeyBinding.Default, hook.Binding);

        Assert.True(HotkeyBinding.TryParse("F5", out var f5));
        hook.Binding = f5;

        // F5 on its own triggers once; holding it repeats nothing.
        Assert.True(hook.ProcessHotkeyTransition(isKeyDown: true, ctrlDown: false, altDown: false, shiftDown: false, winDown: false, isPoe2Foreground: true, out bool first));
        Assert.True(first);
        Assert.True(hook.ProcessHotkeyTransition(isKeyDown: true, ctrlDown: false, altDown: false, shiftDown: false, winDown: false, isPoe2Foreground: true, out bool repeat));
        Assert.False(repeat);
        hook.ProcessHotkeyTransition(isKeyDown: false, ctrlDown: false, altDown: false, shiftDown: false, winDown: false, isPoe2Foreground: true, out _);

        // Ctrl+F5, Alt+F5 and F5 outside PoE2 pass through untouched.
        Assert.False(hook.ProcessHotkeyTransition(isKeyDown: true, ctrlDown: true, altDown: false, shiftDown: false, winDown: false, isPoe2Foreground: true, out bool withCtrl));
        Assert.False(withCtrl);
        Assert.False(hook.ProcessHotkeyTransition(isKeyDown: true, ctrlDown: false, altDown: true, shiftDown: false, winDown: false, isPoe2Foreground: true, out bool withAlt));
        Assert.False(withAlt);
        Assert.False(hook.ProcessHotkeyTransition(isKeyDown: true, ctrlDown: false, altDown: false, shiftDown: false, winDown: false, isPoe2Foreground: false, out bool notPoe));
        Assert.False(notPoe);

        Assert.True(hook.ProcessHotkeyTransition(isKeyDown: true, ctrlDown: false, altDown: false, shiftDown: false, winDown: false, isPoe2Foreground: true, out bool again));
        Assert.True(again);
    }

    [Theory]
    [InlineData("Ctrl+D", HotkeyCheckLevel.Ok)]
    [InlineData("Ctrl+G", HotkeyCheckLevel.Ok)]
    [InlineData("F5", HotkeyCheckLevel.Warning)]
    [InlineData("Ctrl+1", HotkeyCheckLevel.Warning)]
    [InlineData("Ctrl+C", HotkeyCheckLevel.Error)]
    [InlineData("Ctrl+V", HotkeyCheckLevel.Error)]
    [InlineData("Ctrl+Q", HotkeyCheckLevel.Error)]
    [InlineData("Ctrl+T", HotkeyCheckLevel.Error)]
    [InlineData("D", HotkeyCheckLevel.Error)]
    [InlineData("1", HotkeyCheckLevel.Error)]
    [InlineData("Space", HotkeyCheckLevel.Error)]
    [InlineData("Ctrl+Enter", HotkeyCheckLevel.Error)]
    [InlineData("Esc", HotkeyCheckLevel.Error)]
    [InlineData("Tab", HotkeyCheckLevel.Error)]
    public void HotkeyRules_RejectGameAndOverlayKeys(string text, HotkeyCheckLevel expected)
    {
        Assert.True(HotkeyBinding.TryParse(text, out var binding));
        Assert.Equal(text, binding.Label);
        Assert.Equal(expected, HotkeyRules.Check(binding).Level);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Ctrl+Alt+D")]
    [InlineData("Ctrl+C")]
    [InlineData("Banana")]
    public void HotkeyBinding_FallsBackToCtrlD_ForMissingOrRefusedSettings(string? saved)
    {
        Assert.Equal(HotkeyBinding.Default, HotkeyBinding.FromSettingOrDefault(saved));
    }
}
