using System.Runtime.InteropServices;
using System.Text;

namespace SAJGSideBar.Services;

public sealed class WindowDockService
{
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private const int SwShowNoActivate = 4;
    private const int ShowMaximized = 3;
    private const int MonitorDefaultToNearest = 2;
    private const int GwlStyle = -16;
    private const int GwOwner = 4;
    private const long WsThickFrame = 0x00040000L;
    private readonly Dictionary<IntPtr, WindowSnapshot> _originalWindows = new();

    public void DockWindowsBesideSidebar(
        IntPtr sidebarHwnd,
        IntPtr targetMonitorHandle,
        int sidebarLeft,
        int monitorLeft,
        int monitorTop,
        int monitorRight,
        int monitorBottom,
        IntPtr foregroundWindowToKeep = default)
    {
        var didDockForegroundWindow = false;

        EnumWindows((hwnd, _) =>
        {
            if (!CanResizeWindow(hwnd, sidebarHwnd))
            {
                return true;
            }

            if (targetMonitorHandle != IntPtr.Zero
                && MonitorFromWindow(hwnd, MonitorDefaultToNearest) != targetMonitorHandle)
            {
                return true;
            }

            if (!GetWindowRect(hwnd, out var rect))
            {
                return true;
            }

            if (!IntersectsMonitor(rect, monitorLeft, monitorTop, monitorRight, monitorBottom))
            {
                return true;
            }

            if (!_originalWindows.TryGetValue(hwnd, out var snapshot))
            {
                var placement = WindowPlacement.Create();
                if (!GetWindowPlacement(hwnd, ref placement))
                {
                    return true;
                }

                snapshot = new WindowSnapshot(rect, placement);
                _originalWindows.Add(hwnd, snapshot);
            }

            var isForegroundWindow = foregroundWindowToKeep != IntPtr.Zero && hwnd == foregroundWindowToKeep;
            var wasMaximized = snapshot.Placement.ShowCmd == ShowMaximized || IsZoomed(hwnd);
            if (wasMaximized || IsZoomed(hwnd) || isForegroundWindow)
            {
                ShowWindow(hwnd, SwShowNoActivate);
            }

            var left = wasMaximized ? monitorLeft : Math.Max(snapshot.Bounds.Left, monitorLeft);
            var top = wasMaximized ? monitorTop : Math.Max(snapshot.Bounds.Top, monitorTop);
            var bottom = wasMaximized ? monitorBottom : Math.Min(Math.Max(snapshot.Bounds.Bottom, top + 200), monitorBottom);
            if (left >= sidebarLeft - 40)
            {
                return true;
            }

            var adjustedWidth = Math.Max(240, sidebarLeft - left);
            var adjustedHeight = Math.Max(200, bottom - top);
            var setWindowFlags = SwpNoActivate | SwpShowWindow;
            if (!isForegroundWindow)
            {
                setWindowFlags |= SwpNoZOrder;
            }

            SetWindowPos(
                hwnd,
                IntPtr.Zero,
                left,
                top,
                adjustedWidth,
                adjustedHeight,
                setWindowFlags);

            if (isForegroundWindow)
            {
                didDockForegroundWindow = true;
            }

            return true;
        }, IntPtr.Zero);

        if (didDockForegroundWindow && IsWindow(foregroundWindowToKeep))
        {
            SetWindowPos(
                foregroundWindowToKeep,
                IntPtr.Zero,
                0,
                0,
                0,
                0,
                SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
        }
    }

    public void RestoreWindows()
    {
        foreach (var (hwnd, snapshot) in _originalWindows)
        {
            if (!IsWindow(hwnd))
            {
                continue;
            }

            var placement = snapshot.Placement;
            SetWindowPlacement(hwnd, ref placement);
        }

        _originalWindows.Clear();
    }

    private static bool CanResizeWindow(IntPtr hwnd, IntPtr sidebarHwnd)
    {
        if (hwnd == sidebarHwnd || !IsWindowVisible(hwnd) || IsIconic(hwnd))
        {
            return false;
        }

        var className = GetClassName(hwnd);
        if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "#32770")
        {
            return false;
        }

        if (GetWindow(hwnd, GwOwner) != IntPtr.Zero)
        {
            return false;
        }

        var style = GetWindowLongPtr(hwnd, GwlStyle).ToInt64();
        return IsZoomed(hwnd) || (style & WsThickFrame) == WsThickFrame;
    }

    private static bool IntersectsMonitor(NativeRect rect, int left, int top, int right, int bottom)
    {
        return rect.Left < right && rect.Right > left && rect.Top < bottom && rect.Bottom > top;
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
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowPlacement(IntPtr hWnd, ref WindowPlacement lpwndpl);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPlacement(IntPtr hWnd, ref WindowPlacement lpwndpl);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hWnd, int uCmd);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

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

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPlacement
    {
        public int Length;
        public int Flags;
        public int ShowCmd;
        public NativePoint MinPosition;
        public NativePoint MaxPosition;
        public NativeRect NormalPosition;

        public static WindowPlacement Create()
        {
            return new WindowPlacement { Length = Marshal.SizeOf<WindowPlacement>() };
        }
    }

    private readonly record struct WindowSnapshot(NativeRect Bounds, WindowPlacement Placement);
}
