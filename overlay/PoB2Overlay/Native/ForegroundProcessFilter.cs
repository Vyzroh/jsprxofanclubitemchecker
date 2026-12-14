using System.IO;
using System.Runtime.InteropServices;

namespace PoB2Overlay.Native;

public sealed class ForegroundProcessFilter
{
    private static readonly string[] DefaultProcesses =
    {
        "PathOfExileSteam.exe",
        "PathOfExile.exe",
        "PathOfExile_x64.exe",
        "PathOfExile2.exe",
        "PathOfExile_x64Steam.exe"
    };

    private readonly HashSet<string> _allowlist;
    private readonly object _cacheGate = new();
    private IntPtr _cachedHwnd;
    private bool _cachedResult;

    public ForegroundProcessFilter(IEnumerable<string>? allowlistedProcesses = null)
    {
        var items = (allowlistedProcesses ?? DefaultProcesses)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => Path.GetFileName(s.Trim()));
        _allowlist = new HashSet<string>(items, StringComparer.OrdinalIgnoreCase);
        if (_allowlist.Count == 0)
        {
            _allowlist = new HashSet<string>(DefaultProcesses, StringComparer.OrdinalIgnoreCase);
        }
    }

    public bool IsPoe2Window(IntPtr hwnd, string? processName, string? windowClass)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(windowClass) &&
            string.Equals(windowClass.Trim(), "POEWindowClass", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(processName))
        {
            string exeName = Path.GetFileName(processName.Trim());
            if (_allowlist.Contains(exeName))
            {
                return true;
            }
        }

        return false;
    }

    public bool IsPoe2Foreground()
    {
        IntPtr hwnd = Win32Interop.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        lock (_cacheGate)
        {
            if (hwnd == _cachedHwnd)
            {
                return _cachedResult;
            }
        }

        // Match on window class first so the game process is never opened on the normal path;
        // the executable name is only a fallback for windows with a different class.
        bool match = IsPoe2Window(hwnd, null, TryGetWindowClass(hwnd))
            || IsPoe2Window(hwnd, TryGetProcessBasename(hwnd), null);

        lock (_cacheGate)
        {
            _cachedHwnd = hwnd;
            _cachedResult = match;
        }

        return match;
    }

    public bool IsTargetElevatedWhileCurrentProcessIsNot(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || IsCurrentProcessElevated())
        {
            return false;
        }

        Win32Interop.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0)
        {
            return false;
        }

        IntPtr hProc = Win32Interop.OpenProcess(Win32Interop.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero)
        {
            // Access denied opening process with QUERY_LIMITED_INFORMATION often indicates higher integrity level
            return Marshal.GetLastWin32Error() == 5;
        }

        try
        {
            return IsProcessHandleElevated(hProc);
        }
        finally
        {
            Win32Interop.CloseHandle(hProc);
        }
    }

    private static bool IsCurrentProcessElevated()
    {
        using var proc = System.Diagnostics.Process.GetCurrentProcess();
        return IsProcessHandleElevated(proc.Handle);
    }

    private static bool IsProcessHandleElevated(IntPtr processHandle)
    {
        if (!Win32Interop.OpenProcessToken(processHandle, Win32Interop.TOKEN_QUERY, out IntPtr token))
        {
            return false;
        }
        try
        {
            if (!Win32Interop.GetTokenInformation(
                    token,
                    Win32Interop.TokenElevation,
                    out Win32Interop.TOKEN_ELEVATION elevation,
                    Marshal.SizeOf<Win32Interop.TOKEN_ELEVATION>(),
                    out _))
            {
                return false;
            }
            return elevation.TokenIsElevated != 0;
        }
        finally
        {
            Win32Interop.CloseHandle(token);
        }
    }

    private static string? TryGetWindowClass(IntPtr hwnd)
    {
        var buffer = new char[256];
        int len = Win32Interop.GetClassNameW(hwnd, buffer, buffer.Length);
        return len > 0 ? new string(buffer, 0, len) : null;
    }

    private static string? TryGetProcessBasename(IntPtr hwnd)
    {
        Win32Interop.GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0)
        {
            return null;
        }

        IntPtr hProc = Win32Interop.OpenProcess(Win32Interop.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var buffer = new char[512];
            uint size = (uint)buffer.Length;
            if (Win32Interop.QueryFullProcessImageNameW(hProc, 0, buffer, ref size) && size > 0)
            {
                return Path.GetFileName(new string(buffer, 0, (int)size));
            }
            return null;
        }
        finally
        {
            Win32Interop.CloseHandle(hProc);
        }
    }
}
