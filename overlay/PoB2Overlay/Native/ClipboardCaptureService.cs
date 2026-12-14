using System.Runtime.InteropServices;
using System.Text;

namespace PoB2Overlay.Native;

public enum ClipboardCaptureStatus
{
    CapturedItem,
    NoItemHovered,
    NonItemText,
    ClipboardLocked
}

public sealed record ClipboardCaptureResult(ClipboardCaptureStatus Status, string? RawItemText);

public interface IClipboardBackend
{
    uint GetSequenceNumber();
    bool TryGetText(out string? text);
    bool TrySetText(string text);
    bool IsCtrlPhysicallyDown();
    void SendVcTap();
    void SendFullCtrlC();
}

public sealed class Win32ClipboardBackend : IClipboardBackend
{
    public uint GetSequenceNumber() => Win32Interop.GetClipboardSequenceNumber();

    public bool TryGetText(out string? text)
    {
        text = null;
        if (!Win32Interop.IsClipboardFormatAvailable(Win32Interop.CF_UNICODETEXT))
        {
            return true;
        }
        if (!Win32Interop.OpenClipboard(IntPtr.Zero))
        {
            return false;
        }
        try
        {
            IntPtr handle = Win32Interop.GetClipboardData(Win32Interop.CF_UNICODETEXT);
            if (handle == IntPtr.Zero)
            {
                return true;
            }
            IntPtr ptr = Win32Interop.GlobalLock(handle);
            if (ptr == IntPtr.Zero)
            {
                return false;
            }
            try
            {
                text = Marshal.PtrToStringUni(ptr);
                return true;
            }
            finally
            {
                Win32Interop.GlobalUnlock(handle);
            }
        }
        finally
        {
            Win32Interop.CloseClipboard();
        }
    }

    public bool TrySetText(string text)
    {
        if (!Win32Interop.OpenClipboard(IntPtr.Zero))
        {
            return false;
        }
        IntPtr hGlobal = IntPtr.Zero;
        try
        {
            Win32Interop.EmptyClipboard();
            byte[] bytes = Encoding.Unicode.GetBytes(text + "\0");
            hGlobal = Win32Interop.GlobalAlloc(Win32Interop.GMEM_MOVEABLE, (UIntPtr)bytes.Length);
            if (hGlobal == IntPtr.Zero)
            {
                return false;
            }
            IntPtr ptr = Win32Interop.GlobalLock(hGlobal);
            if (ptr == IntPtr.Zero)
            {
                Win32Interop.GlobalFree(hGlobal);
                hGlobal = IntPtr.Zero;
                return false;
            }
            try
            {
                Marshal.Copy(bytes, 0, ptr, bytes.Length);
            }
            finally
            {
                Win32Interop.GlobalUnlock(hGlobal);
            }
            if (Win32Interop.SetClipboardData(Win32Interop.CF_UNICODETEXT, hGlobal) == IntPtr.Zero)
            {
                Win32Interop.GlobalFree(hGlobal);
                hGlobal = IntPtr.Zero;
                return false;
            }
            hGlobal = IntPtr.Zero;
            return true;
        }
        finally
        {
            if (hGlobal != IntPtr.Zero)
            {
                Win32Interop.GlobalFree(hGlobal);
            }
            Win32Interop.CloseClipboard();
        }
    }

    public bool IsCtrlPhysicallyDown() => (Win32Interop.GetAsyncKeyState(Win32Interop.VK_CONTROL) & 0x8000) != 0;

    public void SendVcTap()
    {
        var inputs = new Win32Interop.INPUT[]
        {
            CreateKeyInput(Win32Interop.VK_C, keyUp: false),
            CreateKeyInput(Win32Interop.VK_C, keyUp: true)
        };
        Win32Interop.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Win32Interop.INPUT>());
    }

    public void SendFullCtrlC()
    {
        var inputs = new Win32Interop.INPUT[]
        {
            CreateKeyInput(Win32Interop.VK_LCONTROL, keyUp: false),
            CreateKeyInput(Win32Interop.VK_C, keyUp: false),
            CreateKeyInput(Win32Interop.VK_C, keyUp: true),
            CreateKeyInput(Win32Interop.VK_LCONTROL, keyUp: true)
        };
        Win32Interop.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Win32Interop.INPUT>());
    }

    private static Win32Interop.INPUT CreateKeyInput(ushort vk, bool keyUp) => new()
    {
        type = Win32Interop.INPUT_KEYBOARD,
        u = new Win32Interop.INPUTUNION
        {
            ki = new Win32Interop.KEYBDINPUT
            {
                wVk = vk,
                dwFlags = keyUp ? Win32Interop.KEYEVENTF_KEYUP : 0
            }
        }
    };
}

public sealed class ClipboardCaptureService
{
    private const int MaxRestorableChars = 65536;
    private readonly IClipboardBackend _backend;

    public ClipboardCaptureService(IClipboardBackend backend)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
    }

    public async Task<ClipboardCaptureResult> CaptureHoveredItemAsync(bool restorePriorClipboard, CancellationToken ct = default)
    {
        string? priorSnapshot = null;
        if (restorePriorClipboard && TryReadWithRetry(out string? existing) && IsRestorableNonItem(existing))
        {
            priorSnapshot = existing;
        }

        uint prevSeq = _backend.GetSequenceNumber();

        if (_backend.IsCtrlPhysicallyDown())
        {
            _backend.SendVcTap();
        }
        else
        {
            _backend.SendFullCtrlC();
        }

        bool changed = false;
        for (int elapsed = 0; elapsed <= 90; elapsed += 4)
        {
            ct.ThrowIfCancellationRequested();
            if (_backend.GetSequenceNumber() != prevSeq)
            {
                changed = true;
                break;
            }
            if (elapsed < 90)
            {
                await Task.Delay(4, ct).ConfigureAwait(false);
            }
        }

        if (!changed)
        {
            return new ClipboardCaptureResult(ClipboardCaptureStatus.NoItemHovered, null);
        }

        if (!TryReadWithRetry(out string? copied))
        {
            return new ClipboardCaptureResult(ClipboardCaptureStatus.ClipboardLocked, null);
        }

        if (priorSnapshot is not null)
        {
            _backend.TrySetText(priorSnapshot);
        }

        if (!LooksLikePoeItem(copied))
        {
            return new ClipboardCaptureResult(ClipboardCaptureStatus.NonItemText, copied);
        }

        return new ClipboardCaptureResult(ClipboardCaptureStatus.CapturedItem, copied);
    }

    private bool TryReadWithRetry(out string? text)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (_backend.TryGetText(out text))
            {
                return true;
            }
            Thread.Sleep(5);
        }
        text = null;
        return false;
    }

    private static bool IsRestorableNonItem(string? text)
        => !string.IsNullOrEmpty(text)
           && text.Length <= MaxRestorableChars
           && !LooksLikePoeItem(text);

    public static bool LooksLikePoeItem(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        string trimmed = text.TrimStart();
        return trimmed.StartsWith("Item Class:", StringComparison.Ordinal)
               || trimmed.StartsWith("Rarity:", StringComparison.Ordinal);
    }
}
