using System.Runtime.InteropServices;
using System.Text;

namespace SAJGSideBar.Services;

public sealed class MaximizedWindowRailGuardService
{
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const int MonitorDefaultToNearest = 2;
    private const int SwMaximize = 3;
    private const int ChromiumInvisibleFrameTolerance = 12;
    private readonly HashSet<IntPtr> _clippedChromiumWindows = new();

    public void ClearAllClips()
    {
        foreach (var hwnd in _clippedChromiumWindows.ToArray())
        {
            ClearWindowRegion(hwnd);
        }

        _clippedChromiumWindows.Clear();
    }

    public void KeepMaximizedWindowsOutOfRail(
        IntPtr sidebarHwnd,
        IntPtr railAppBarHwnd,
        IntPtr targetMonitorHandle,
        int railLeft,
        int workLeft,
        int workTop,
        int workBottom)
    {
        var clippedThisPass = new HashSet<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            var className = GetClassName(hwnd);
            if (!CanAdjustWindow(hwnd, sidebarHwnd, railAppBarHwnd, className)
                || !IsZoomed(hwnd))
            {
                ClearTrackedClip(hwnd);
                return true;
            }

            if (targetMonitorHandle != IntPtr.Zero
                && MonitorFromWindow(hwnd, MonitorDefaultToNearest) != targetMonitorHandle)
            {
                ClearTrackedClip(hwnd);
                return true;
            }

            if (!GetWindowRect(hwnd, out var rect)
                || rect.Right <= railLeft + 2)
            {
                ClearTrackedClip(hwnd);
                return true;
            }

            var width = Math.Max(240, railLeft - workLeft);
            var height = Math.Max(160, workBottom - workTop);
            if (IsChromiumWindow(className))
            {
                if (TryRefreshChromiumMaximizedBounds(hwnd, railLeft, out var refreshedRect))
                {
                    ClearTrackedClip(hwnd);
                    return true;
                }

                ClipChromiumWindowToRail(hwnd, refreshedRect, railLeft);
                clippedThisPass.Add(hwnd);
                return true;
            }

            ClearTrackedClip(hwnd);
            if (Math.Abs(rect.Left - workLeft) <= 2
                && Math.Abs(rect.Top - workTop) <= 2
                && Math.Abs((rect.Right - rect.Left) - width) <= 2
                && Math.Abs((rect.Bottom - rect.Top) - height) <= 2)
            {
                return true;
            }

            SetWindowPos(
                hwnd,
                IntPtr.Zero,
                workLeft,
                workTop,
                width,
                height,
                SwpNoZOrder | SwpNoActivate | SwpShowWindow);

            return true;
        }, IntPtr.Zero);

        foreach (var hwnd in _clippedChromiumWindows.ToArray())
        {
            if (!clippedThisPass.Contains(hwnd))
            {
                ClearWindowRegion(hwnd);
                _clippedChromiumWindows.Remove(hwnd);
            }
        }
    }

    private static bool CanAdjustWindow(IntPtr hwnd, IntPtr sidebarHwnd, IntPtr railAppBarHwnd, string className)
    {
        if (hwnd == sidebarHwnd
            || hwnd == railAppBarHwnd
            || !IsWindowVisible(hwnd)
            || IsIconic(hwnd))
        {
            return false;
        }

        return className is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd");
    }

    private static bool IsChromiumWindow(string className)
    {
        return className.StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal);
    }

    private void ClipChromiumWindowToRail(IntPtr hwnd, NativeRect rect, int railLeft)
    {
        var visibleWidth = Math.Max(1, railLeft - rect.Left);
        var windowWidth = Math.Max(1, rect.Right - rect.Left);
        var windowHeight = Math.Max(1, rect.Bottom - rect.Top);

        if (visibleWidth >= windowWidth - 2)
        {
            ClearTrackedClip(hwnd);
            return;
        }

        var region = CreateRectRgn(0, 0, visibleWidth, windowHeight);
        if (region == IntPtr.Zero)
        {
            return;
        }

        if (SetWindowRgn(hwnd, region, true) == 0)
        {
            DeleteObject(region);
            return;
        }

        _clippedChromiumWindows.Add(hwnd);
    }

    private static bool TryRefreshChromiumMaximizedBounds(IntPtr hwnd, int railLeft, out NativeRect rect)
    {
        GetWindowRect(hwnd, out rect);
        if (rect.Right <= railLeft + ChromiumInvisibleFrameTolerance)
        {
            return true;
        }

        ShowWindow(hwnd, SwMaximize);
        GetWindowRect(hwnd, out rect);
        return rect.Right <= railLeft + ChromiumInvisibleFrameTolerance;
    }

    private void ClearTrackedClip(IntPtr hwnd)
    {
        if (_clippedChromiumWindows.Remove(hwnd))
        {
            ClearWindowRegion(hwnd);
        }
    }

    private static void ClearWindowRegion(IntPtr hwnd)
    {
        if (hwnd != IntPtr.Zero && IsWindow(hwnd))
        {
            SetWindowRgn(hwnd, IntPtr.Zero, true);
        }
    }

    private static string GetClassName(IntPtr hwnd)
    {
        var buffer = new StringBuilder(256);
        var length = GetClassName(hwnd, buffer, buffer.Capacity);
        return length <= 0 ? string.Empty : buffer.ToString();
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int dwFlags);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
