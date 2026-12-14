using System.Runtime.InteropServices;

namespace PoB2Overlay.Native;

public sealed class HotkeyHookService : IDisposable
{
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYUP = 0x0105;

    private readonly ForegroundProcessFilter _filter;
    private readonly Win32Interop.HookProc _keyboardProc;
    private readonly Win32Interop.HookProc _mouseProc;
    private readonly object _boundsGate = new();
    private IntPtr _keyboardHookHandle;
    private IntPtr _mouseHookHandle;
    private RectInt32 _overlayBoundsPx;
    private volatile bool _isOverlayVisible;
    private volatile bool _allowNonPoeDismiss;
    private volatile bool _hotkeyKeyDown;
    // Ctrl flag in bit 16, virtual key in the low bits, so the hook thread reads the binding in one go.
    private volatile int _packedBinding = Pack(HotkeyBinding.Default);
    private bool _disposed;

    public HotkeyHookService(ForegroundProcessFilter filter)
    {
        _filter = filter ?? throw new ArgumentNullException(nameof(filter));
        _keyboardProc = KeyboardHookCallback;
        _mouseProc = MouseHookCallback;
    }

    public event Action? ItemCheckTriggered;
    public event Action? DismissTriggered;
    public event Action? CycleSlotTriggered;
    public event Action? OutsideClickTriggered;

    public bool IsOverlayVisible
    {
        get => _isOverlayVisible;
        set
        {
            RectInt32 bounds;
            lock (_boundsGate)
            {
                bounds = _overlayBoundsPx;
            }
            UpdateOverlayVisibility(value, bounds);
        }
    }

    public bool AllowNonPoeDismiss
    {
        get => _allowNonPoeDismiss;
        set => _allowNonPoeDismiss = value;
    }

    /// <summary>The item-check hotkey. Defaults to Ctrl+D.</summary>
    public HotkeyBinding Binding
    {
        get => Unpack(_packedBinding);
        set
        {
            _packedBinding = Pack(value);
            _hotkeyKeyDown = false;
        }
    }

    private static int Pack(HotkeyBinding b) => (b.Ctrl ? 0x10000 : 0) | (b.VirtualKey & 0xFFFF);

    private static HotkeyBinding Unpack(int packed) => new((packed & 0x10000) != 0, packed & 0xFFFF);

    public void Start()
    {
        if (_keyboardHookHandle != IntPtr.Zero)
        {
            return;
        }
        IntPtr module = Win32Interop.GetModuleHandleW(null);
        _keyboardHookHandle = Win32Interop.SetWindowsHookExW(Win32Interop.WH_KEYBOARD_LL, _keyboardProc, module, 0);
    }

    public void UpdateOverlayVisibility(bool visible, RectInt32 overlayBoundsPx)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
        {
            dispatcher.InvokeAsync(() => ApplyOverlayVisibilityOnUiThread(visible, overlayBoundsPx));
            return;
        }
        ApplyOverlayVisibilityOnUiThread(visible, overlayBoundsPx);
    }

    private void ApplyOverlayVisibilityOnUiThread(bool visible, RectInt32 overlayBoundsPx)
    {
        lock (_boundsGate)
        {
            _overlayBoundsPx = overlayBoundsPx;
        }
        _isOverlayVisible = visible;
        if (visible && _mouseHookHandle == IntPtr.Zero)
        {
            IntPtr module = Win32Interop.GetModuleHandleW(null);
            _mouseHookHandle = Win32Interop.SetWindowsHookExW(Win32Interop.WH_MOUSE_LL, _mouseProc, module, 0);
        }
        else if (!visible && _mouseHookHandle != IntPtr.Zero)
        {
            Win32Interop.UnhookWindowsHookEx(_mouseHookHandle);
            _mouseHookHandle = IntPtr.Zero;
        }
    }

    /// <summary>
    /// Handles a press or release of the hotkey's main key. Returns true when the key should be
    /// kept from the game. Only the first press triggers a check; auto-repeat while held is swallowed
    /// without triggering, so one press always means one Ctrl+C.
    /// </summary>
    public bool ProcessHotkeyTransition(bool isKeyDown, bool ctrlDown, bool altDown, bool shiftDown, bool winDown, bool isPoe2Foreground, out bool shouldTrigger)
    {
        shouldTrigger = false;
        if (!isKeyDown)
        {
            _hotkeyKeyDown = false;
            return false;
        }

        var binding = Binding;
        bool modifiersMatch = ctrlDown == binding.Ctrl && !altDown && !shiftDown && !winDown;
        if (!modifiersMatch || !isPoe2Foreground)
        {
            if (binding.Ctrl && !ctrlDown)
            {
                _hotkeyKeyDown = false;
            }
            return false;
        }

        if (!_hotkeyKeyDown)
        {
            _hotkeyKeyDown = true;
            shouldTrigger = true;
        }

        // Suppress the physical & auto-repeated hotkey from reaching PoE2 while held
        return true;
    }

    public bool ShouldHandleOverlayEscape(bool ctrlDown, bool altDown, bool winDown, bool isPoe2Foreground)
        => _isOverlayVisible && !ctrlDown && !altDown && !winDown && (_allowNonPoeDismiss || isPoe2Foreground);

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var info = Marshal.PtrToStructure<Win32Interop.KBDLLHOOKSTRUCT>(lParam);
            bool isKeyUp = wParam == (IntPtr)WM_KEYUP || wParam == (IntPtr)WM_SYSKEYUP;
            bool isKeyDown = wParam == (IntPtr)Win32Interop.WM_KEYDOWN || wParam == (IntPtr)Win32Interop.WM_SYSKEYDOWN;

            if (isKeyUp)
            {
                var binding = Binding;
                bool isCtrlKey = info.vkCode == Win32Interop.VK_CONTROL || info.vkCode == Win32Interop.VK_LCONTROL || info.vkCode == Win32Interop.VK_RCONTROL;
                if (info.vkCode == binding.VirtualKey || (binding.Ctrl && isCtrlKey))
                {
                    _hotkeyKeyDown = false;
                }
            }
            else if (isKeyDown)
            {
                bool ctrlDown = IsKeyDown(Win32Interop.VK_CONTROL);
                bool altDown = IsKeyDown(Win32Interop.VK_MENU);
                bool shiftDown = IsKeyDown(Win32Interop.VK_SHIFT);
                bool winDown = IsKeyDown(Win32Interop.VK_LWIN) || IsKeyDown(Win32Interop.VK_RWIN);

                var binding = Binding;
                if (info.vkCode == binding.VirtualKey)
                {
                    bool poeFg = binding.Matches((int)info.vkCode, ctrlDown, altDown, shiftDown, winDown) && _filter.IsPoe2Foreground();
                    if (ProcessHotkeyTransition(true, ctrlDown, altDown, shiftDown, winDown, poeFg, out bool trigger))
                    {
                        if (trigger)
                        {
                            Task.Run(() => ItemCheckTriggered?.Invoke());
                        }
                        return (IntPtr)1;
                    }
                }
                else if (info.vkCode == Win32Interop.VK_ESCAPE &&
                         ShouldHandleOverlayEscape(ctrlDown, altDown, winDown, _filter.IsPoe2Foreground()))
                {
                    Task.Run(() => DismissTriggered?.Invoke());
                    return (IntPtr)1;
                }
                else if (_isOverlayVisible && info.vkCode == Win32Interop.VK_TAB && !ctrlDown && !altDown && !shiftDown && !winDown)
                {
                    if (_allowNonPoeDismiss || _filter.IsPoe2Foreground())
                    {
                        Task.Run(() => CycleSlotTriggered?.Invoke());
                        return (IntPtr)1;
                    }
                }
            }
        }

        return Win32Interop.CallNextHookEx(_keyboardHookHandle, nCode, wParam, lParam);
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _isOverlayVisible &&
            (wParam == (IntPtr)Win32Interop.WM_LBUTTONDOWN || wParam == (IntPtr)Win32Interop.WM_RBUTTONDOWN))
        {
            RectInt32 bounds;
            lock (_boundsGate)
            {
                bounds = _overlayBoundsPx;
            }
            var info = Marshal.PtrToStructure<Win32Interop.MSLLHOOKSTRUCT>(lParam);
            bool inside = info.pt.X >= bounds.Left
                          && info.pt.X <= bounds.Right
                          && info.pt.Y >= bounds.Top
                          && info.pt.Y <= bounds.Bottom;
            if (!inside)
            {
                Task.Run(() => OutsideClickTriggered?.Invoke());
            }
        }

        return Win32Interop.CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
    }

    private static bool IsKeyDown(int vk) => (Win32Interop.GetAsyncKeyState(vk) & 0x8000) != 0;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        if (_mouseHookHandle != IntPtr.Zero)
        {
            Win32Interop.UnhookWindowsHookEx(_mouseHookHandle);
            _mouseHookHandle = IntPtr.Zero;
        }
        if (_keyboardHookHandle != IntPtr.Zero)
        {
            Win32Interop.UnhookWindowsHookEx(_keyboardHookHandle);
            _keyboardHookHandle = IntPtr.Zero;
        }
    }
}
