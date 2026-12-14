using System.Runtime.InteropServices;

namespace PoB2Overlay.Native;

public sealed class HotkeyHookService : IDisposable
{
    private readonly ForegroundProcessFilter _filter;
    private readonly Win32Interop.HookProc _keyboardProc;
    private readonly Win32Interop.HookProc _mouseProc;
    private IntPtr _keyboardHookHandle;
    private IntPtr _mouseHookHandle;
    private RectInt32 _overlayBoundsPx;
    private volatile bool _isOverlayVisible;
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
        set => UpdateOverlayVisibility(value, _overlayBoundsPx);
    }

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
        _overlayBoundsPx = overlayBoundsPx;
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

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == (IntPtr)Win32Interop.WM_KEYDOWN || wParam == (IntPtr)Win32Interop.WM_SYSKEYDOWN))
        {
            var info = Marshal.PtrToStructure<Win32Interop.KBDLLHOOKSTRUCT>(lParam);
            bool ctrlDown = IsKeyDown(Win32Interop.VK_CONTROL);
            bool altDown = IsKeyDown(Win32Interop.VK_MENU);
            bool shiftDown = IsKeyDown(Win32Interop.VK_SHIFT);
            bool winDown = IsKeyDown(Win32Interop.VK_LWIN) || IsKeyDown(Win32Interop.VK_RWIN);

            if (info.vkCode == Win32Interop.VK_D && ctrlDown && !altDown && !shiftDown && !winDown)
            {
                if (_filter.IsPoe2Foreground())
                {
                    Task.Run(() => ItemCheckTriggered?.Invoke());
                    return (IntPtr)1;
                }
            }
            else if (_isOverlayVisible && info.vkCode == Win32Interop.VK_ESCAPE && !ctrlDown && !altDown && !winDown)
            {
                if (_filter.IsPoe2Foreground())
                {
                    Task.Run(() => DismissTriggered?.Invoke());
                    return (IntPtr)1;
                }
            }
            else if (_isOverlayVisible && info.vkCode == Win32Interop.VK_TAB && !ctrlDown && !altDown && !shiftDown && !winDown)
            {
                if (_filter.IsPoe2Foreground())
                {
                    Task.Run(() => CycleSlotTriggered?.Invoke());
                    return (IntPtr)1;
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
            var info = Marshal.PtrToStructure<Win32Interop.MSLLHOOKSTRUCT>(lParam);
            bool inside = info.pt.X >= _overlayBoundsPx.Left
                          && info.pt.X <= _overlayBoundsPx.Right
                          && info.pt.Y >= _overlayBoundsPx.Top
                          && info.pt.Y <= _overlayBoundsPx.Bottom;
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
