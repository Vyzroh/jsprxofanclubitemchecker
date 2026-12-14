namespace PoB2Overlay.Native;

public readonly record struct PointInt32(int X, int Y);
public readonly record struct SizeInt32(int Width, int Height);
public readonly record struct RectInt32(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

public static class OverlayPositioner
{
    public static RectInt32 CalculateBounds(
        PointInt32 cursorPx,
        SizeInt32 overlaySizePx,
        RectInt32 monitorWorkAreaPx,
        int cursorOffsetPx = 24,
        int edgePaddingPx = 12)
    {
        int width = Math.Min(overlaySizePx.Width, Math.Max(100, monitorWorkAreaPx.Width - 2 * edgePaddingPx));
        int height = Math.Min(overlaySizePx.Height, Math.Max(100, monitorWorkAreaPx.Height - 2 * edgePaddingPx));

        int minX = monitorWorkAreaPx.Left + edgePaddingPx;
        int maxX = Math.Max(minX, monitorWorkAreaPx.Right - edgePaddingPx - width);
        int minY = monitorWorkAreaPx.Top + edgePaddingPx;
        int maxY = Math.Max(minY, monitorWorkAreaPx.Bottom - edgePaddingPx - height);

        int x = cursorPx.X + cursorOffsetPx;
        if (x + width > monitorWorkAreaPx.Right - edgePaddingPx)
        {
            x = cursorPx.X - width - cursorOffsetPx;
        }

        int y = cursorPx.Y - 40;
        x = Math.Clamp(x, minX, maxX);
        y = Math.Clamp(y, minY, maxY);

        return new RectInt32(x, y, x + width, y + height);
    }

    public static bool TryGetMonitorInfoAtCursor(out PointInt32 cursorPx, out RectInt32 workAreaPx, out double dpiScale)
    {
        cursorPx = default;
        workAreaPx = new RectInt32(0, 0, 1920, 1080);
        dpiScale = 1.0;

        if (!Win32Interop.GetCursorPos(out var pt))
        {
            return false;
        }

        cursorPx = new PointInt32(pt.X, pt.Y);
        IntPtr monitor = Win32Interop.MonitorFromPoint(pt, Win32Interop.MONITOR_DEFAULTTONEAREST);
        var mi = new Win32Interop.MONITORINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Win32Interop.MONITORINFO>() };
        if (monitor != IntPtr.Zero && Win32Interop.GetMonitorInfoW(monitor, ref mi))
        {
            workAreaPx = new RectInt32(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom);
            try
            {
                if (Win32Interop.GetDpiForMonitor(monitor, 0, out uint dpiX, out _) == 0 && dpiX > 0)
                {
                    dpiScale = dpiX / 96.0;
                }
            }
            catch
            {
                dpiScale = 1.0;
            }
            return true;
        }

        return false;
    }
}
