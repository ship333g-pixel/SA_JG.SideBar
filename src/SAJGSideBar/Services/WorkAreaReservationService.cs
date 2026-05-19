using System.Runtime.InteropServices;
using System.Text;

namespace SAJGSideBar.Services;

public sealed class WorkAreaReservationService
{
    private const int SpiSetWorkArea = 0x002F;
    private string? _reservedDeviceName;
    private NativeRect _restoreWorkArea;
    private NativeRect _reservedWorkArea;

    public void ReserveRightRail(
        string deviceName,
        int monitorLeft,
        int monitorTop,
        int monitorRight,
        int monitorBottom,
        int currentWorkLeft,
        int currentWorkTop,
        int currentWorkRight,
        int currentWorkBottom,
        int railLeft)
    {
        var desiredWorkArea = new NativeRect
        {
            Left = currentWorkLeft,
            Top = currentWorkTop,
            Right = railLeft,
            Bottom = currentWorkBottom
        };

        if (desiredWorkArea.Right <= desiredWorkArea.Left
            || desiredWorkArea.Top >= desiredWorkArea.Bottom)
        {
            Restore();
            return;
        }

        if (!string.Equals(_reservedDeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
        {
            Restore();
            _restoreWorkArea = CalculateBaseWorkArea(
                monitorLeft,
                monitorTop,
                monitorRight,
                monitorBottom,
                currentWorkLeft,
                currentWorkTop,
                currentWorkRight,
                currentWorkBottom);
        }

        if (string.Equals(_reservedDeviceName, deviceName, StringComparison.OrdinalIgnoreCase)
            && AreEqual(_reservedWorkArea, desiredWorkArea))
        {
            return;
        }

        var workArea = desiredWorkArea;
        if (!SystemParametersInfo(SpiSetWorkArea, 0, ref workArea, 0))
        {
            return;
        }

        _reservedDeviceName = deviceName;
        _reservedWorkArea = desiredWorkArea;
    }

    public void Restore()
    {
        if (string.IsNullOrWhiteSpace(_reservedDeviceName))
        {
            return;
        }

        var restore = _restoreWorkArea;
        SystemParametersInfo(SpiSetWorkArea, 0, ref restore, 0);
        _reservedDeviceName = null;
        _restoreWorkArea = default;
        _reservedWorkArea = default;
    }

    private static NativeRect CalculateBaseWorkArea(
        int monitorLeft,
        int monitorTop,
        int monitorRight,
        int monitorBottom,
        int currentWorkLeft,
        int currentWorkTop,
        int currentWorkRight,
        int currentWorkBottom)
    {
        var baseWorkArea = new NativeRect
        {
            Left = monitorLeft,
            Top = monitorTop,
            Right = monitorRight,
            Bottom = monitorBottom
        };

        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd))
            {
                return true;
            }

            var className = GetClassName(hwnd);
            if (className is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
                || !GetWindowRect(hwnd, out var rect)
                || !Intersects(rect, monitorLeft, monitorTop, monitorRight, monitorBottom))
            {
                return true;
            }

            var intersectionLeft = Math.Max(rect.Left, monitorLeft);
            var intersectionTop = Math.Max(rect.Top, monitorTop);
            var intersectionRight = Math.Min(rect.Right, monitorRight);
            var intersectionBottom = Math.Min(rect.Bottom, monitorBottom);
            var intersectionWidth = intersectionRight - intersectionLeft;
            var intersectionHeight = intersectionBottom - intersectionTop;
            var monitorWidth = monitorRight - monitorLeft;
            var monitorHeight = monitorBottom - monitorTop;

            if (intersectionHeight >= monitorHeight * 0.75)
            {
                if (intersectionLeft <= monitorLeft + 2)
                {
                    baseWorkArea.Left = Math.Max(baseWorkArea.Left, intersectionRight);
                }
                else if (intersectionRight >= monitorRight - 2)
                {
                    baseWorkArea.Right = Math.Min(baseWorkArea.Right, intersectionLeft);
                }
            }
            else if (intersectionWidth >= monitorWidth * 0.75)
            {
                if (intersectionTop <= monitorTop + 2)
                {
                    baseWorkArea.Top = Math.Max(baseWorkArea.Top, intersectionBottom);
                }
                else if (intersectionBottom >= monitorBottom - 2)
                {
                    baseWorkArea.Bottom = Math.Min(baseWorkArea.Bottom, intersectionTop);
                }
            }

            return true;
        }, IntPtr.Zero);

        if (baseWorkArea.Left >= baseWorkArea.Right
            || baseWorkArea.Top >= baseWorkArea.Bottom)
        {
            return new NativeRect
            {
                Left = currentWorkLeft,
                Top = currentWorkTop,
                Right = currentWorkRight,
                Bottom = currentWorkBottom
            };
        }

        return baseWorkArea;
    }

    private static bool Intersects(NativeRect rect, int left, int top, int right, int bottom)
    {
        return rect.Left < right && rect.Right > left && rect.Top < bottom && rect.Bottom > top;
    }

    private static bool AreEqual(NativeRect left, NativeRect right)
    {
        return left.Left == right.Left
               && left.Top == right.Top
               && left.Right == right.Right
               && left.Bottom == right.Bottom;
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

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(int uiAction, int uiParam, ref NativeRect pvParam, int fWinIni);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
