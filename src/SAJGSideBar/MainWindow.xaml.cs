using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using SAJGSideBar.Models;
using SAJGSideBar.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace SAJGSideBar;

public partial class MainWindow : Window
{
    private const double DefaultExpandedWidth = 378;
    private const int RailWidth = 48;
    private const double MinimumExpandedWidth = RailWidth + 280;
    private const int NativeResizeGripWidth = 10;
    private const int MaxBookmarks = 30;
    private const int AppBarCallbackMessage = 0x8001;
    private static readonly TimeSpan AutoHideGracePeriod = TimeSpan.FromMilliseconds(650);
    private const string MobileUserAgent = "Mozilla/5.0 (Linux; Android 13; Pixel 7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Mobile Safari/537.36 EdgA/124.0.0.0";
    private const string DesktopUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36 Edg/124.0.0.0";
    private readonly BookmarkStore _store = new();
    private readonly SidebarSettingsStore _settingsStore = new();
    private readonly WindowDockService _windowDockService = new();
    private readonly MaximizedWindowRailGuardService _maximizedWindowRailGuardService = new();
    private readonly WorkAreaReservationService _workAreaReservationService = new();
    private readonly DispatcherTimer _autoHideTimer;
    private readonly DispatcherTimer _railGuardTimer;
    private readonly DispatcherTimer _bookmarkHoldTimer;
    private readonly DispatcherTimer _bookmarkStateSaveTimer;
    private readonly WinEventDelegate _winEventDelegate;
    private readonly List<IntPtr> _winEventHooks = new();
    private readonly Dictionary<string, WebView2> _browserCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<WebView2, SidebarBookmark> _bookmarkByBrowser = new();
    private readonly HashSet<WebView2> _desktopModeBrowsers = new();
    private readonly string _faviconDirectory;
    private readonly string _webViewProfileDirectory;
    private SidebarSettings _settings = new();
    private CoreWebView2Environment? _webViewEnvironment;
    private IntPtr _hwnd;
    private IntPtr _railAppBarHwnd;
    private IntPtr _lastExternalForegroundWindow;
    private HwndSource? _railAppBarSource;
    private WebView2? _currentBrowser;
    private WebView2? _scratchBrowser;
    private string? _targetMonitorDeviceName;
    private bool _isExpanded = true;
    private bool _isLoaded;
    private bool _isResizing;
    private bool _isReorderingBookmark;
    private bool _suppressNextBookmarkClick;
    private bool _suppressMobileToggleChange;
    private bool _isRailAppBarRegistered;
    private bool _isRailAppBarEffective;
    private bool _isUpdatingRailAppBar;
    private DateTime _lastRailGuardRequestAt = DateTime.MinValue;
    private DateTime _lastPointerInsideAt = DateTime.UtcNow;
    private Point _resizeStartPoint;
    private Point _bookmarkDragStartPoint;
    private double _resizeStartWidth = DefaultExpandedWidth;
    private double _expandedWidth = DefaultExpandedWidth;
    private SidebarBookmark? _pressedBookmark;

    public ObservableCollection<SidebarBookmark> Bookmarks { get; } = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;

        _faviconDirectory = AppPaths.GetAppDataPath("favicons");
        Directory.CreateDirectory(_faviconDirectory);

        _webViewProfileDirectory = AppPaths.GetAppDataPath("WebView2Profile");

        _autoHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _autoHideTimer.Tick += (_, _) =>
        {
            UpdateAutoHideState();
        };

        _railGuardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _railGuardTimer.Tick += (_, _) =>
        {
            GuardMaximizedWindowsFromRail();
        };

        _winEventDelegate = HandleWinEvent;

        _bookmarkHoldTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _bookmarkHoldTimer.Tick += (_, _) =>
        {
            _bookmarkHoldTimer.Stop();
            if (_pressedBookmark is not null)
            {
                _isReorderingBookmark = true;
                _suppressNextBookmarkClick = true;
                Mouse.OverrideCursor = Cursors.SizeNS;
            }
        };

        _bookmarkStateSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _bookmarkStateSaveTimer.Tick += async (_, _) =>
        {
            _bookmarkStateSaveTimer.Stop();
            await _store.SaveAsync(Bookmarks);
        };
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        await InitializeWebViewEnvironmentAsync();

        _settings = await _settingsStore.LoadAsync();
        if (!_settings.AppliedPermanentRailWidthReduction)
        {
            _settings.ExpandedWidth = Math.Max(DefaultExpandedWidth, _settings.ExpandedWidth * 0.8);
            _settings.AppliedPermanentRailWidthReduction = true;
            await _settingsStore.SaveAsync(_settings);
        }

        _expandedWidth = ClampExpandedWidth(_settings.ExpandedWidth);
        _targetMonitorDeviceName = NormalizeMonitorDeviceName(_settings.MonitorDeviceName);
        AutoHideToggle.IsChecked = _settings.AutoHideEnabled;
        PinToggle.IsChecked = _settings.IsPinned;
        SyncMobileToggleWithBrowser(null);

        PositionAtRightEdge(expanded: true);
        ReserveRailForWindows();
        PositionAtRightEdge(expanded: true);

        foreach (var bookmark in await _store.LoadAsync())
        {
            Bookmarks.Add(bookmark);
        }

        var first = Bookmarks.FirstOrDefault();
        if (first is not null)
        {
            await ShowBookmarkAsync(first);
        }

        _isLoaded = true;
        MarkPointerActivity();
        _autoHideTimer.Start();
        _railGuardTimer.Start();
        StartRailGuardHooks();
        _ = Dispatcher.BeginInvoke(() =>
        {
            PositionAtRightEdge(expanded: _isExpanded);
        }, DispatcherPriority.ApplicationIdle);

        if (_settings.IsPinned)
        {
            ActivatePinnedMode();
        }
        else
        {
            ExpandSidebar();
        }
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);

        var style = GetWindowLong(_hwnd, GwlExStyle);
        SetWindowLong(_hwnd, GwlExStyle, style | WsExToolWindow);
        DisableRoundedCorners();
    }

    private void ConfigureWebView(WebView2 browser)
    {
        browser.CoreWebView2.Settings.AreDevToolsEnabled = true;
        browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
        browser.CoreWebView2.Settings.IsGeneralAutofillEnabled = true;
        browser.CoreWebView2.Settings.IsPasswordAutosaveEnabled = true;
        browser.CoreWebView2.Profile.IsGeneralAutofillEnabled = true;
        browser.CoreWebView2.Profile.IsPasswordAutosaveEnabled = true;
        browser.CoreWebView2.Profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.None;
        ApplyUserAgent(browser);
        browser.CoreWebView2.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            if (!string.IsNullOrWhiteSpace(args.Uri))
            {
                browser.CoreWebView2.Navigate(args.Uri);
            }
        };
        browser.CoreWebView2.DocumentTitleChanged += (_, _) =>
        {
            if (browser == _currentBrowser)
            {
                Title = browser.CoreWebView2.DocumentTitle;
            }
        };
        browser.CoreWebView2.SourceChanged += (_, _) =>
        {
            PersistBookmarkCurrentUrl(browser);
            if (browser == _currentBrowser)
            {
                UpdateNavigationButtons();
            }
        };
        browser.CoreWebView2.HistoryChanged += (_, _) =>
        {
            if (browser == _currentBrowser)
            {
                UpdateNavigationButtons();
            }
        };
    }

    private async void Bookmark_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressNextBookmarkClick)
        {
            _suppressNextBookmarkClick = false;
            e.Handled = true;
            return;
        }

        if (sender is Button { DataContext: SidebarBookmark bookmark })
        {
            ExpandSidebar();
            await ShowBookmarkAsync(bookmark);
        }
    }

    private async void Bookmark_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button { DataContext: SidebarBookmark bookmark })
        {
            return;
        }

        if (e.ClickCount >= 3)
        {
            _bookmarkHoldTimer.Stop();
            _pressedBookmark = null;
            _isReorderingBookmark = false;
            _suppressNextBookmarkClick = true;
            Mouse.OverrideCursor = null;

            ExpandSidebar();
            await ResetBookmarkToOriginalAsync(bookmark);
            return;
        }

        _pressedBookmark = bookmark;
        _bookmarkDragStartPoint = e.GetPosition(BookmarksList);
        _isReorderingBookmark = false;
        _suppressNextBookmarkClick = false;
        _bookmarkHoldTimer.Stop();
        _bookmarkHoldTimer.Start();
    }

    private void Bookmark_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressedBookmark is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var currentPoint = e.GetPosition(BookmarksList);
        if (!_isReorderingBookmark && Math.Abs(currentPoint.Y - _bookmarkDragStartPoint.Y) > 12)
        {
            _bookmarkHoldTimer.Stop();
            return;
        }

        if (!_isReorderingBookmark)
        {
            return;
        }

        MovePressedBookmarkToPoint(currentPoint);
        e.Handled = true;
    }

    private async void Bookmark_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _bookmarkHoldTimer.Stop();

        if (_isReorderingBookmark)
        {
            await _store.SaveAsync(Bookmarks);
            e.Handled = true;
        }

        _pressedBookmark = null;
        _isReorderingBookmark = false;
        Mouse.OverrideCursor = null;
    }

    private async void AddButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new UrlPromptWindow
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            await OpenTemporaryUrlAsync(dialog.Url);
        }
    }

    private async void BookmarkButton_Click(object sender, RoutedEventArgs e)
    {
        var currentUrl = _currentBrowser?.Source?.ToString();
        if (string.IsNullOrWhiteSpace(currentUrl))
        {
            return;
        }

        if (Bookmarks.Count >= MaxBookmarks)
        {
            MessageBox.Show(
                "You have reached the limit of 30 bookmarks.",
                "SA JG-SideBar",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var title = string.IsNullOrWhiteSpace(_currentBrowser?.CoreWebView2?.DocumentTitle)
            ? new Uri(currentUrl).Host
            : _currentBrowser.CoreWebView2.DocumentTitle;

        if (Bookmarks.Any(b => string.Equals(b.Url, currentUrl, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(
                "This page is already saved in the sidebar.",
                "SA JG-SideBar",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var iconUrl = _currentBrowser is null ? "" : await CaptureFaviconAsync(_currentBrowser, currentUrl);
        var bookmark = BookmarkStore.Create(title, currentUrl, iconUrl);
        Bookmarks.Add(bookmark);

        if (_currentBrowser is not null)
        {
            _browserCache[bookmark.Url] = _currentBrowser;
            _bookmarkByBrowser[_currentBrowser] = bookmark;

            if (ReferenceEquals(_scratchBrowser, _currentBrowser))
            {
                _scratchBrowser = null;
            }
        }

        await _store.SaveAsync(Bookmarks);
    }

    private void OpenInBrowserButton_Click(object sender, RoutedEventArgs e)
    {
        var currentUrl = _currentBrowser?.Source?.ToString();
        if (string.IsNullOrWhiteSpace(currentUrl)
            || !Uri.TryCreate(currentUrl, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.ToString())
            {
                UseShellExecute = true
            });
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }

    private async void Bookmark_RightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button { Tag: string url })
        {
            return;
        }

        var bookmark = Bookmarks.FirstOrDefault(b => string.Equals(b.Url, url, StringComparison.OrdinalIgnoreCase));
        if (bookmark is null)
        {
            return;
        }

        Bookmarks.Remove(bookmark);
        RemoveCachedBrowser(bookmark);
        await _store.SaveAsync(Bookmarks);
        e.Handled = true;
    }

    private void MovePressedBookmarkToPoint(Point point)
    {
        if (_pressedBookmark is null)
        {
            return;
        }

        var currentIndex = Bookmarks.IndexOf(_pressedBookmark);
        if (currentIndex < 0)
        {
            return;
        }

        var targetIndex = Math.Clamp((int)(point.Y / 42), 0, Math.Max(0, Bookmarks.Count - 1));
        if (targetIndex == currentIndex)
        {
            return;
        }

        Bookmarks.Move(currentIndex, targetIndex);
    }

    private void ResizeHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        ExpandSidebar();
        _isResizing = true;
        _resizeStartPoint = PointToScreen(e.GetPosition(this));
        _resizeStartWidth = _expandedWidth;
        ResizeHandle.CaptureMouse();
        e.Handled = true;
    }

    private void ResizeHandle_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isResizing)
        {
            return;
        }

        var currentPoint = PointToScreen(e.GetPosition(this));
        var delta = _resizeStartPoint.X - currentPoint.X;
        _expandedWidth = ClampExpandedWidth(_resizeStartWidth + delta);
        PositionAtRightEdge(expanded: true);
        if (_settings.IsPinned)
        {
            DockOtherWindows();
        }
        e.Handled = true;
    }

    private async void ResizeHandle_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isResizing)
        {
            return;
        }

        _isResizing = false;
        ResizeHandle.ReleaseMouseCapture();
        _settings.ExpandedWidth = _expandedWidth;
        await _settingsStore.SaveAsync(_settings);
        e.Handled = true;
    }

    private async Task OpenTemporaryUrlAsync(string url)
    {
        var browser = await GetScratchBrowserAsync();
        SetBrowserMobileMode(browser, useMobileSite: true);
        ShowBrowser(browser, bookmark: null);
        var normalized = BuildNavigationUrl(url, useMobileSite: true);
        browser.Source = new Uri(normalized);
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentBrowser?.CoreWebView2?.CanGoBack == true)
        {
            _currentBrowser.CoreWebView2.GoBack();
        }
    }

    private void ForwardButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentBrowser?.CoreWebView2?.CanGoForward == true)
        {
            _currentBrowser.CoreWebView2.GoForward();
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        _currentBrowser?.CoreWebView2?.Reload();
    }

    private async void MobileMode_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded || _suppressMobileToggleChange)
        {
            return;
        }

        if (_currentBrowser is null)
        {
            SyncMobileToggleWithBrowser(null);
            return;
        }

        var useMobileSite = MobileToggle.IsChecked == true;
        SetBrowserMobileMode(_currentBrowser, useMobileSite);
        SyncMobileToggleWithBrowser(_currentBrowser);

        if (_currentBrowser.Source is not null)
        {
            var normalized = BuildNavigationUrl(_currentBrowser.Source.ToString(), useMobileSite);
            _currentBrowser.CoreWebView2.Navigate(normalized);
        }

        await _settingsStore.SaveAsync(_settings);
    }

    private async void AutoHide_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded)
        {
            return;
        }

        _settings.AutoHideEnabled = AutoHideToggle.IsChecked == true;
        await _settingsStore.SaveAsync(_settings);

        if (AutoHideToggle.IsChecked == true)
        {
            CollapseSidebar();
        }
        else
        {
            ExpandSidebar();
        }
    }

    private async void Pin_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isLoaded)
        {
            return;
        }

        _settings.IsPinned = PinToggle.IsChecked == true;
        await _settingsStore.SaveAsync(_settings);

        if (_settings.IsPinned)
        {
            ActivatePinnedMode();
        }
        else
        {
            DeactivatePinnedMode();
        }
    }

    private async void SwitchMonitorButton_Click(object sender, RoutedEventArgs e)
    {
        var monitors = GetAvailableMonitors();
        if (monitors.Count <= 1)
        {
            return;
        }

        var currentMonitor = GetTargetMonitorSnapshot();
        var currentIndex = monitors.FindIndex(m =>
            string.Equals(m.DeviceName, currentMonitor.DeviceName, StringComparison.OrdinalIgnoreCase));
        var nextMonitor = monitors[(currentIndex + 1 + monitors.Count) % monitors.Count];

        _targetMonitorDeviceName = nextMonitor.DeviceName;
        _settings.MonitorDeviceName = nextMonitor.DeviceName;
        await _settingsStore.SaveAsync(_settings);

        MarkPointerActivity();
        _windowDockService.RestoreWindows();
        ExpandSidebar();
        PositionAtRightEdge(expanded: true);
        ReserveRailForWindows();
        PositionAtRightEdge(expanded: true);

        if (_settings.IsPinned)
        {
            DockOtherWindows();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    public void RevealFromExternalLaunch()
    {
        MarkPointerActivity();
        Show();
        ExpandSidebar();
        PositionAtRightEdge(expanded: true);
        Activate();
    }

    private void ExpandSidebar()
    {
        if (_isExpanded)
        {
            PositionAtRightEdge(expanded: true);
            return;
        }

        _isExpanded = true;
        PositionAtRightEdge(expanded: true);
    }

    private void CollapseSidebar()
    {
        if (!_isExpanded)
        {
            return;
        }

        _isExpanded = false;
        PositionAtRightEdge(expanded: false);
    }

    private void PositionAtRightEdge(bool expanded)
    {
        var area = GetCurrentMonitorBounds();
        Height = area.Height;
        Top = area.Top;

        var width = expanded ? _expandedWidth : RailWidth;
        ApplyWidth(width);
        Left = area.Right - width;

        if (expanded)
        {
            MinWidth = MinimumExpandedWidth;
            MaxWidth = area.Width * 0.9;
        }
    }

    private static double ClampExpandedWidth(double width)
    {
        var max = Math.Max(MinimumExpandedWidth, SystemParameters.VirtualScreenWidth * 0.9);
        return Math.Clamp(width, MinimumExpandedWidth, max);
    }

    private void ActivatePinnedMode()
    {
        var foregroundWindow = GetExternalForegroundWindowCandidate();
        MarkPointerActivity();
        ExpandSidebar();
        DockOtherWindows(foregroundWindow);
    }

    private void DeactivatePinnedMode()
    {
        _windowDockService.RestoreWindows();
        PositionAtRightEdge(expanded: true);

        if (AutoHideToggle.IsChecked == true)
        {
            CollapseSidebar();
        }
    }

    private void ApplyWidth(double width)
    {
        MinWidth = 0;
        MaxWidth = double.PositiveInfinity;
        Width = width;
    }

    private void ReserveRailForWindows()
    {
        _workAreaReservationService.Restore();
        UpdateReservedRailAppBar();
        UpdateReservedRailWorkAreaFallback();
        GuardMaximizedWindowsFromRail();
    }

    private void UpdateReservedRailWorkAreaFallback()
    {
        if (_isRailAppBarEffective)
        {
            _workAreaReservationService.Restore();
            return;
        }

        var monitor = GetTargetMonitorSnapshot();
        var (scaleX, _) = GetMonitorDipScale(monitor.Handle);
        var railWidthPixels = Math.Max(1, (int)Math.Round(RailWidth / scaleX));
        var railLeft = monitor.Monitor.Right - railWidthPixels;

        _workAreaReservationService.ReserveRightRail(
            monitor.DeviceName,
            monitor.Monitor.Left,
            monitor.Monitor.Top,
            monitor.Monitor.Right,
            monitor.Monitor.Bottom,
            monitor.Work.Left,
            monitor.Work.Top,
            monitor.Work.Right,
            monitor.Work.Bottom,
            railLeft);
    }

    private void GuardMaximizedWindowsFromRail()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        var monitor = GetTargetMonitorSnapshot();
        var (scaleX, _) = GetMonitorDipScale(monitor.Handle);
        var railWidthPixels = Math.Max(1, (int)Math.Round(RailWidth / scaleX));
        var railLeft = monitor.Monitor.Right - railWidthPixels;

        _maximizedWindowRailGuardService.KeepMaximizedWindowsOutOfRail(
            _hwnd,
            _railAppBarHwnd,
            monitor.Handle,
            railLeft,
            monitor.Work.Left,
            monitor.Work.Top,
            monitor.Work.Bottom);
    }

    private void StartRailGuardHooks()
    {
        if (_winEventHooks.Count > 0)
        {
            return;
        }

        AddRailGuardHook(EventSystemForeground, EventSystemForeground);
        AddRailGuardHook(EventSystemMoveSizeEnd, EventSystemMoveSizeEnd);
        AddRailGuardHook(EventSystemMinimizeEnd, EventSystemMinimizeEnd);
        AddRailGuardHook(EventObjectShow, EventObjectShow);
        AddRailGuardHook(EventObjectLocationChange, EventObjectLocationChange);
    }

    private void AddRailGuardHook(uint eventMin, uint eventMax)
    {
        var hook = SetWinEventHook(
            eventMin,
            eventMax,
            IntPtr.Zero,
            _winEventDelegate,
            0,
            0,
            WineventOutOfContext | WineventSkipOwnProcess);

        if (hook != IntPtr.Zero)
        {
            _winEventHooks.Add(hook);
        }
    }

    private void StopRailGuardHooks()
    {
        foreach (var hook in _winEventHooks)
        {
            UnhookWinEvent(hook);
        }

        _winEventHooks.Clear();
    }

    private void HandleWinEvent(
        IntPtr hook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint eventThread,
        uint eventTime)
    {
        if (!_isLoaded || hwnd == IntPtr.Zero || hwnd == _hwnd || hwnd == _railAppBarHwnd)
        {
            return;
        }

        if (eventType == EventObjectLocationChange
            && (idObject != ObjIdWindow || idChild != ChildIdSelf))
        {
            return;
        }

        if (eventType == EventSystemForeground && IsExternalForegroundCandidate(hwnd))
        {
            _lastExternalForegroundWindow = hwnd;
        }

        RequestRailGuard();
    }

    private void RequestRailGuard()
    {
        var now = DateTime.UtcNow;
        if (now - _lastRailGuardRequestAt < TimeSpan.FromMilliseconds(80))
        {
            return;
        }

        _lastRailGuardRequestAt = now;
        Dispatcher.BeginInvoke(GuardMaximizedWindowsFromRail, DispatcherPriority.Background);
    }

    private void UpdateReservedRailAppBar()
    {
        if (_hwnd == IntPtr.Zero || _isUpdatingRailAppBar)
        {
            return;
        }

        _isUpdatingRailAppBar = true;
        try
        {
            var monitor = GetTargetMonitorSnapshot();
            var (scaleX, _) = GetMonitorDipScale(monitor.Handle);
            var railWidthPixels = Math.Max(1, (int)Math.Round(RailWidth / scaleX));
            var requestedRect = new NativeRect
            {
                Left = monitor.Monitor.Right - railWidthPixels,
                Top = monitor.Work.Top,
                Right = monitor.Monitor.Right,
                Bottom = monitor.Work.Bottom
            };

            EnsureRailAppBarWindow(requestedRect);
            if (_railAppBarHwnd == IntPtr.Zero)
            {
                return;
            }

            if (!_isRailAppBarRegistered)
            {
                var registration = AppBarData.Create(_railAppBarHwnd);
                registration.CallbackMessage = AppBarCallbackMessage;
                if (SHAppBarMessage(AbmNew, ref registration) == UIntPtr.Zero)
                {
                    _isRailAppBarEffective = false;
                    return;
                }

                _isRailAppBarRegistered = true;
            }

            var appBar = AppBarData.Create(_railAppBarHwnd);
            appBar.Edge = AbeRight;
            appBar.Rect = requestedRect;

            SHAppBarMessage(AbmQueryPos, ref appBar);
            appBar.Rect.Top = requestedRect.Top;
            appBar.Rect.Right = requestedRect.Right;
            appBar.Rect.Bottom = requestedRect.Bottom;
            appBar.Rect.Left = appBar.Rect.Right - railWidthPixels;
            SHAppBarMessage(AbmSetPos, ref appBar);

            MoveWindow(
                _railAppBarHwnd,
                appBar.Rect.Left,
                appBar.Rect.Top,
                Math.Max(1, appBar.Rect.Right - appBar.Rect.Left),
                Math.Max(1, appBar.Rect.Bottom - appBar.Rect.Top),
                repaint: false);

            var updatedMonitor = GetTargetMonitorSnapshot();
            _isRailAppBarEffective = updatedMonitor.Work.Right <= requestedRect.Right - railWidthPixels + 2;
            if (!_isRailAppBarEffective)
            {
                RemoveReservedRailAppBar();
            }
        }
        finally
        {
            _isUpdatingRailAppBar = false;
        }
    }

    private void EnsureRailAppBarWindow(NativeRect rect)
    {
        if (_railAppBarSource is not null && _railAppBarHwnd != IntPtr.Zero)
        {
            MoveWindow(
                _railAppBarHwnd,
                rect.Left,
                rect.Top,
                Math.Max(1, rect.Right - rect.Left),
                Math.Max(1, rect.Bottom - rect.Top),
                repaint: false);
            return;
        }

        var parameters = new HwndSourceParameters("SA JG-SideBar Rail Reservation")
        {
            Width = Math.Max(1, rect.Right - rect.Left),
            Height = Math.Max(1, rect.Bottom - rect.Top),
            PositionX = rect.Left,
            PositionY = rect.Top,
            WindowStyle = WsPopup | WsVisible,
            ExtendedWindowStyle = WsExToolWindow | WsExNoActivate,
            UsesPerPixelOpacity = true
        };

        _railAppBarSource = new HwndSource(parameters)
        {
            RootVisual = new Grid { Background = System.Windows.Media.Brushes.Transparent }
        };
        _railAppBarSource.AddHook(RailAppBarWndProc);
        _railAppBarHwnd = _railAppBarSource.Handle;
    }

    private void RemoveReservedRailAppBar()
    {
        _isRailAppBarEffective = false;

        if (_isRailAppBarRegistered && _railAppBarHwnd != IntPtr.Zero)
        {
            var appBar = AppBarData.Create(_railAppBarHwnd);
            SHAppBarMessage(AbmRemove, ref appBar);
            _isRailAppBarRegistered = false;
        }

        if (_railAppBarSource is not null)
        {
            _railAppBarSource.RemoveHook(RailAppBarWndProc);
            _railAppBarSource.Dispose();
            _railAppBarSource = null;
            _railAppBarHwnd = IntPtr.Zero;
        }
    }

    private IntPtr RailAppBarWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == AppBarCallbackMessage)
        {
            if (wParam.ToInt64() == AbnPosChanged)
            {
                Dispatcher.BeginInvoke(() =>
                {
                    UpdateReservedRailAppBar();
                    PositionAtRightEdge(expanded: _isExpanded);
                }, DispatcherPriority.ApplicationIdle);
            }

            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WmWindowPosChanged && _isRailAppBarRegistered)
        {
            var appBar = AppBarData.Create(_railAppBarHwnd);
            SHAppBarMessage(AbmWindowPosChanged, ref appBar);
        }

        return IntPtr.Zero;
    }

    private void DisableRoundedCorners()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        var preference = DwmWindowCornerPreferenceDoNotRound;
        _ = DwmSetWindowAttribute(
            _hwnd,
            DwmWindowCornerPreferenceAttribute,
            ref preference,
            sizeof(int));
    }

    private async Task InitializeWebViewEnvironmentAsync()
    {
        Directory.CreateDirectory(_webViewProfileDirectory);
        TryMigrateLegacyWebViewProfile();
        var options = new CoreWebView2EnvironmentOptions
        {
            EnableTrackingPrevention = false
        };
        _webViewEnvironment ??= await CoreWebView2Environment.CreateAsync(null, _webViewProfileDirectory, options);
    }

    private void TryMigrateLegacyWebViewProfile()
    {
        if (Directory.EnumerateFileSystemEntries(_webViewProfileDirectory).Any())
        {
            return;
        }

        var legacyProfiles = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "SA JG-SideBar.exe.WebView2"),
            Path.Combine(AppContext.BaseDirectory, "SAJGSideBar.exe.WebView2"),
            Path.Combine(AppContext.BaseDirectory, "EdgeStandaloneSidebar.exe.WebView2")
        };

        foreach (var legacyProfile in legacyProfiles)
        {
            if (!Directory.Exists(legacyProfile)
                || string.Equals(Path.GetFullPath(legacyProfile), Path.GetFullPath(_webViewProfileDirectory), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            AppPaths.CopyDirectoryBestEffort(legacyProfile, _webViewProfileDirectory);
            return;
        }
    }

    private async Task ShowBookmarkAsync(SidebarBookmark bookmark)
    {
        if (!_browserCache.TryGetValue(bookmark.Url, out var browser))
        {
            browser = await CreateBrowserAsync();
            _browserCache[bookmark.Url] = browser;
            _bookmarkByBrowser[browser] = bookmark;
            SetBrowserMobileMode(browser, useMobileSite: true);

            browser.Source = new Uri(BuildNavigationUrl(GetBookmarkResumeUrl(bookmark), useMobileSite: true));
        }

        ShowBrowser(browser, bookmark);
    }

    private async Task ResetBookmarkToOriginalAsync(SidebarBookmark bookmark)
    {
        if (!_browserCache.TryGetValue(bookmark.Url, out var browser))
        {
            await ShowBookmarkAsync(bookmark);
            return;
        }

        ShowBrowser(browser, bookmark);
        browser.CoreWebView2.Navigate(BuildNavigationUrl(bookmark.Url, IsBrowserMobileMode(browser)));
    }

    private static string GetBookmarkResumeUrl(SidebarBookmark bookmark)
    {
        return string.IsNullOrWhiteSpace(bookmark.CurrentUrl)
            ? bookmark.Url
            : bookmark.CurrentUrl;
    }

    private async Task<WebView2> GetScratchBrowserAsync()
    {
        if (_scratchBrowser is not null)
        {
            return _scratchBrowser;
        }

        _scratchBrowser = await CreateBrowserAsync();
        return _scratchBrowser;
    }

    private async Task<WebView2> CreateBrowserAsync()
    {
        var browser = new WebView2
        {
            DefaultBackgroundColor = System.Drawing.Color.White,
            Visibility = Visibility.Hidden
        };

        BrowserHost.Children.Add(browser);
        await browser.EnsureCoreWebView2Async(_webViewEnvironment);
        ConfigureWebView(browser);
        return browser;
    }

    private void ShowBrowser(WebView2 browser, SidebarBookmark? bookmark)
    {
        foreach (UIElement child in BrowserHost.Children)
        {
            child.Visibility = ReferenceEquals(child, browser) ? Visibility.Visible : Visibility.Hidden;
        }

        _currentBrowser = browser;
        UpdateNavigationButtons();
        SyncMobileToggleWithBrowser(browser);
    }

    private void RemoveCachedBrowser(SidebarBookmark bookmark)
    {
        if (!_browserCache.Remove(bookmark.Url, out var browser))
        {
            return;
        }

        _bookmarkByBrowser.Remove(browser);
        _desktopModeBrowsers.Remove(browser);
        BrowserHost.Children.Remove(browser);
        browser.Dispose();

        if (browser == _currentBrowser)
        {
            _currentBrowser = null;
            UpdateNavigationButtons();
        }
    }

    private void ScheduleBookmarkStateSave()
    {
        if (!_isLoaded)
        {
            return;
        }

        _bookmarkStateSaveTimer.Stop();
        _bookmarkStateSaveTimer.Start();
    }

    private void PersistBookmarkCurrentUrl(WebView2 browser)
    {
        if (!_bookmarkByBrowser.TryGetValue(browser, out var bookmark)
            || browser.Source is null
            || !browser.Source.IsAbsoluteUri
            || browser.Source.Scheme is not ("http" or "https"))
        {
            return;
        }

        bookmark.CurrentUrl = browser.Source.ToString();
        ScheduleBookmarkStateSave();
    }

    private void ApplyUserAgent(WebView2 browser)
    {
        if (browser.CoreWebView2 is null)
        {
            return;
        }

        browser.CoreWebView2.Settings.UserAgent = IsBrowserMobileMode(browser) ? MobileUserAgent : DesktopUserAgent;
    }

    private void UpdateNavigationButtons()
    {
        BackButton.IsEnabled = _currentBrowser?.CoreWebView2?.CanGoBack == true;
        ForwardButton.IsEnabled = _currentBrowser?.CoreWebView2?.CanGoForward == true;
    }

    private bool IsBrowserMobileMode(WebView2? browser)
    {
        return browser is null || !_desktopModeBrowsers.Contains(browser);
    }

    private void SetBrowserMobileMode(WebView2 browser, bool useMobileSite)
    {
        if (useMobileSite)
        {
            _desktopModeBrowsers.Remove(browser);
        }
        else
        {
            _desktopModeBrowsers.Add(browser);
        }

        ApplyUserAgent(browser);
    }

    private void SyncMobileToggleWithBrowser(WebView2? browser)
    {
        var useMobileSite = IsBrowserMobileMode(browser);
        _suppressMobileToggleChange = true;
        MobileToggle.IsChecked = useMobileSite;
        MobileToggle.ToolTip = useMobileSite
            ? "Switch to desktop site"
            : "Switch to mobile site";
        _suppressMobileToggleChange = false;
    }

    private async Task<string> CaptureFaviconAsync(WebView2 browser, string url)
    {
        if (browser.CoreWebView2 is null)
        {
            return "";
        }

        try
        {
            await using var faviconStream = await browser.CoreWebView2.GetFaviconAsync(CoreWebView2FaviconImageFormat.Png);
            if (faviconStream is not null)
            {
                var filePath = Path.Combine(_faviconDirectory, $"{HashForFileName(url)}-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.png");
                await using var file = File.Create(filePath);
                await faviconStream.CopyToAsync(file);
                return filePath;
            }
        }
        catch
        {
            // Some pages expose only a favicon URI or block favicon retrieval; fall back below.
        }

        return browser.CoreWebView2.FaviconUri ?? "";
    }

    private static string HashForFileName(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }

    private string BuildNavigationUrl(string url, bool useMobileSite)
    {
        var normalized = BookmarkStore.NormalizeUrl(url);
        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri))
        {
            return normalized;
        }

        return useMobileSite
            ? ConvertToMobileUrl(uri).ToString()
            : ConvertToDesktopUrl(uri).ToString();
    }

    private static Uri ConvertToMobileUrl(Uri uri)
    {
        var builder = new UriBuilder(RemoveDesktopQueryParameters(uri));
        var host = builder.Host.ToLowerInvariant();

        builder.Host = host switch
        {
            "youtube.com" or "www.youtube.com" => "m.youtube.com",
            "facebook.com" or "www.facebook.com" => "m.facebook.com",
            _ => builder.Host
        };

        return builder.Uri;
    }

    private static Uri ConvertToDesktopUrl(Uri uri)
    {
        var builder = new UriBuilder(RemoveDesktopQueryParameters(uri));
        var host = builder.Host.ToLowerInvariant();

        builder.Host = host switch
        {
            "m.youtube.com" => "www.youtube.com",
            "m.facebook.com" => "www.facebook.com",
            _ => builder.Host
        };

        return builder.Uri;
    }

    private static Uri RemoveDesktopQueryParameters(Uri uri)
    {
        if (string.IsNullOrWhiteSpace(uri.Query))
        {
            return uri;
        }

        var kept = uri.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(part =>
            {
                var key = part.Split('=', 2)[0];
                return !key.Equals("app", StringComparison.OrdinalIgnoreCase)
                       && !key.Equals("desktop", StringComparison.OrdinalIgnoreCase)
                       && !key.Equals("persist_app", StringComparison.OrdinalIgnoreCase);
            });

        var builder = new UriBuilder(uri)
        {
            Query = string.Join("&", kept)
        };

        return builder.Uri;
    }

    private void DockOtherWindows(IntPtr foregroundWindowToRestore = default)
    {
        var monitor = GetTargetMonitorSnapshot();
        var (scaleX, _) = GetMonitorDipScale(monitor.Handle);

        _windowDockService.DockWindowsBesideSidebar(
            _hwnd,
            monitor.Handle,
            (int)Math.Round(Left / scaleX),
            monitor.Work.Left,
            monitor.Work.Top,
            monitor.Work.Right,
            monitor.Work.Bottom,
            foregroundWindowToRestore);

        if (foregroundWindowToRestore != IntPtr.Zero)
        {
            RestoreExternalForegroundWindowSequence(foregroundWindowToRestore, monitor.Handle);
        }
    }

    private void DockOtherWindows(int sidebarLeft, IntPtr monitorHandle, NativeRect monitorWork)
    {
        _windowDockService.DockWindowsBesideSidebar(
            _hwnd,
            monitorHandle,
            sidebarLeft,
            monitorWork.Left,
            monitorWork.Top,
            monitorWork.Right,
            monitorWork.Bottom);
    }

    private bool IsExternalForegroundCandidate(IntPtr hwnd)
    {
        return hwnd != IntPtr.Zero
               && hwnd != _hwnd
               && hwnd != _railAppBarHwnd
               && IsWindow(hwnd)
               && IsWindowVisible(hwnd)
               && !IsIconic(hwnd);
    }

    private IntPtr GetExternalForegroundWindowCandidate()
    {
        var foregroundWindow = GetForegroundWindow();
        return IsExternalForegroundCandidate(foregroundWindow)
            ? foregroundWindow
            : _lastExternalForegroundWindow;
    }

    private void RestoreExternalForegroundWindowSequence(IntPtr hwnd, IntPtr monitorHandle)
    {
        RestoreExternalForegroundWindow(hwnd, monitorHandle);
        Dispatcher.BeginInvoke(
            () => RestoreExternalForegroundWindow(hwnd, monitorHandle),
            DispatcherPriority.ApplicationIdle);

        var attempts = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
        timer.Tick += (_, _) =>
        {
            attempts++;
            RestoreExternalForegroundWindow(hwnd, monitorHandle);

            if (attempts >= 4)
            {
                timer.Stop();
            }
        };
        timer.Start();
    }

    private void RestoreExternalForegroundWindow(IntPtr hwnd, IntPtr monitorHandle)
    {
        if (!IsExternalForegroundCandidate(hwnd))
        {
            return;
        }

        if (monitorHandle != IntPtr.Zero
            && MonitorFromWindow(hwnd, MonitorDefaultToNearest) != monitorHandle)
        {
            return;
        }

        var foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        var targetThread = GetWindowThreadProcessId(hwnd, out _);
        var currentThread = GetCurrentThreadId();
        var attachedForeground = false;
        var attachedTarget = false;

        try
        {
            if (foregroundThread != 0 && foregroundThread != currentThread)
            {
                attachedForeground = AttachThreadInput(currentThread, foregroundThread, true);
            }

            if (targetThread != 0 && targetThread != currentThread)
            {
                attachedTarget = AttachThreadInput(currentThread, targetThread, true);
            }

            BringWindowToTop(hwnd);
            SetWindowPos(hwnd, HwndTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow);
            SetWindowPos(hwnd, HwndNoTopMost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpShowWindow);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attachedTarget)
            {
                AttachThreadInput(currentThread, targetThread, false);
            }

            if (attachedForeground)
            {
                AttachThreadInput(currentThread, foregroundThread, false);
            }
        }
    }

    private void UpdateAutoHideState()
    {
        if (!_isLoaded || AutoHideToggle.IsChecked != true || _isResizing)
        {
            return;
        }

        if (IsPointerInsideWindow())
        {
            MarkPointerActivity();
            ExpandSidebar();
            return;
        }

        if (_isExpanded && DateTime.UtcNow - _lastPointerInsideAt > AutoHideGracePeriod)
        {
            CollapseSidebar();
        }
    }

    private void MarkPointerActivity()
    {
        _lastPointerInsideAt = DateTime.UtcNow;
    }

    private bool IsPointerInsideWindow()
    {
        if (_hwnd == IntPtr.Zero || !GetCursorPos(out var cursor))
        {
            return IsMouseOver;
        }

        var source = HwndSource.FromHwnd(_hwnd);
        var transform = source?.CompositionTarget?.TransformToDevice ?? default;
        var scaleX = transform.M11 == 0 ? 1 : transform.M11;
        var scaleY = transform.M22 == 0 ? 1 : transform.M22;
        var left = Left * scaleX;
        var top = Top * scaleY;
        var right = (Left + Width) * scaleX;
        var bottom = (Top + Height) * scaleY;

        return cursor.X >= left - 2 && cursor.X <= right + 2 && cursor.Y >= top && cursor.Y <= bottom;
    }

    private RectDips GetCurrentMonitorBounds()
    {
        var monitor = GetTargetMonitorSnapshot();
        var (scaleX, scaleY) = GetMonitorDipScale(monitor.Handle);

        return new RectDips(
            monitor.Work.Left * scaleX,
            monitor.Work.Top * scaleY,
            (monitor.Monitor.Right - monitor.Work.Left) * scaleX,
            (monitor.Work.Bottom - monitor.Work.Top) * scaleY);
    }

    private MonitorSnapshot GetTargetMonitorSnapshot()
    {
        var monitors = GetAvailableMonitors();
        if (monitors.Count == 0)
        {
            var fallback = SystemParameters.WorkArea;
            var scale = GetFallbackDeviceScale();
            var fallbackRect = new NativeRect
            {
                Left = (int)Math.Round(fallback.Left * scale),
                Top = (int)Math.Round(fallback.Top * scale),
                Right = (int)Math.Round(fallback.Right * scale),
                Bottom = (int)Math.Round(fallback.Bottom * scale)
            };
            return new MonitorSnapshot(
                IntPtr.Zero,
                fallbackRect,
                fallbackRect,
                "",
                isPrimary: true);
        }

        if (!string.IsNullOrWhiteSpace(_targetMonitorDeviceName))
        {
            var savedMonitor = monitors.FirstOrDefault(m =>
                string.Equals(m.DeviceName, _targetMonitorDeviceName, StringComparison.OrdinalIgnoreCase));
            if (!savedMonitor.IsEmpty)
            {
                return savedMonitor;
            }
        }

        if (_hwnd != IntPtr.Zero)
        {
            var nearestHandle = MonitorFromWindow(_hwnd, MonitorDefaultToNearest);
            var nearest = monitors.FirstOrDefault(m => m.Handle == nearestHandle);
            if (!nearest.IsEmpty)
            {
                return nearest;
            }
        }

        return monitors.FirstOrDefault(m => m.IsPrimary) is { IsEmpty: false } primary
            ? primary
            : monitors[0];
    }

    private List<MonitorSnapshot> GetAvailableMonitors()
    {
        var monitors = new List<MonitorSnapshot>();
        EnumDisplayMonitors(
            IntPtr.Zero,
            IntPtr.Zero,
            (IntPtr monitorHandle, IntPtr hdcMonitor, ref NativeRect monitorRect, IntPtr data) =>
            {
                var monitorInfo = MonitorInfoEx.Create();
                if (GetMonitorInfoEx(monitorHandle, ref monitorInfo))
                {
                    monitors.Add(new MonitorSnapshot(
                        monitorHandle,
                        monitorInfo.Monitor,
                        monitorInfo.Work,
                        monitorInfo.DeviceName,
                        (monitorInfo.Flags & MonitorInfoPrimary) == MonitorInfoPrimary));
                }

                return true;
            },
            IntPtr.Zero);

        return monitors
            .OrderByDescending(m => m.IsPrimary)
            .ThenBy(m => m.Work.Left)
            .ThenBy(m => m.Work.Top)
            .ToList();
    }

    private (double ScaleX, double ScaleY) GetMonitorDipScale(IntPtr monitorHandle)
    {
        if (monitorHandle != IntPtr.Zero)
        {
            try
            {
                if (GetDpiForMonitor(monitorHandle, 0, out var dpiX, out var dpiY) == 0
                    && dpiX > 0
                    && dpiY > 0)
                {
                    return (96d / dpiX, 96d / dpiY);
                }
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }
        }

        if (_hwnd != IntPtr.Zero)
        {
            var source = HwndSource.FromHwnd(_hwnd);
            var transform = source?.CompositionTarget?.TransformFromDevice ?? default;
            if (transform.M11 != 0 && transform.M22 != 0)
            {
                return (transform.M11, transform.M22);
            }
        }

        var scale = GetFallbackDeviceScale();
        return (1d / scale, 1d / scale);
    }

    private static double GetFallbackDeviceScale()
    {
        return 1;
    }

    private static string? NormalizeMonitorDeviceName(string? deviceName)
    {
        return string.IsNullOrWhiteSpace(deviceName) ? null : deviceName.Trim();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int wmNcHitTest = 0x0084;
        const int wmSizing = 0x0214;
        const int wmExitSizeMove = 0x0232;
        const int wmDisplayChange = 0x007E;
        const int wmSettingChange = 0x001A;

        if (msg == wmNcHitTest && CanNativeResizeFromLeft(lParam))
        {
            handled = true;
            return new IntPtr(HtLeft);
        }

        if (msg == wmSizing)
        {
            UpdateNativeResizeBounds(lParam);
            handled = false;
            return IntPtr.Zero;
        }

        if (msg == wmExitSizeMove)
        {
            SaveWidthAfterNativeResize();
            return IntPtr.Zero;
        }

        if (msg is wmDisplayChange or wmSettingChange)
        {
            ReserveRailForWindows();
            PositionAtRightEdge(expanded: _isExpanded);
            if (_settings.IsPinned)
            {
                DockOtherWindows();
            }
        }

        return IntPtr.Zero;
    }

    private bool CanNativeResizeFromLeft(IntPtr lParam)
    {
        if (!_isExpanded || _hwnd == IntPtr.Zero || _isReorderingBookmark)
        {
            return false;
        }

        var cursorX = GetSignedLoWord(lParam);
        var cursorY = GetSignedHiWord(lParam);

        if (!GetWindowRect(_hwnd, out var rect))
        {
            return false;
        }

        return cursorX >= rect.Left
               && cursorX <= rect.Left + NativeResizeGripWidth
               && cursorY >= rect.Top
               && cursorY <= rect.Bottom;
    }

    private void UpdateNativeResizeBounds(IntPtr lParam)
    {
        if (!_isExpanded || lParam == IntPtr.Zero)
        {
            return;
        }

        var rect = Marshal.PtrToStructure<NativeRect>(lParam);
        var monitor = GetTargetMonitorSnapshot();
        var monitorWork = monitor.Work;
        var (scaleX, _) = GetMonitorDipScale(monitor.Handle);

        var requestedWidthDips = (rect.Right - rect.Left) * scaleX;
        _expandedWidth = ClampExpandedWidth(requestedWidthDips);

        var widthPixels = (int)Math.Round(_expandedWidth / scaleX);
        rect.Right = monitor.Monitor.Right;
        rect.Left = rect.Right - widthPixels;
        rect.Top = monitorWork.Top;
        rect.Bottom = monitorWork.Bottom;

        Marshal.StructureToPtr(rect, lParam, false);

        if (_settings.IsPinned)
        {
            DockOtherWindows(rect.Left, monitor.Handle, monitorWork);
        }
    }

    private async void SaveWidthAfterNativeResize()
    {
        if (!_isExpanded)
        {
            return;
        }

        _expandedWidth = ClampExpandedWidth(Width);
        _settings.ExpandedWidth = _expandedWidth;
        await _settingsStore.SaveAsync(_settings);

        PositionAtRightEdge(expanded: true);
        if (_settings.IsPinned)
        {
            DockOtherWindows();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _bookmarkStateSaveTimer.Stop();
        _railGuardTimer.Stop();
        StopRailGuardHooks();
        RemoveReservedRailAppBar();
        _workAreaReservationService.Restore();
        _maximizedWindowRailGuardService.ClearAllClips();
        _store.SaveAsync(Bookmarks).GetAwaiter().GetResult();
        _windowDockService.RestoreWindows();
        base.OnClosed(e);
    }

    private const int GwlExStyle = -20;
    private const int WsPopup = unchecked((int)0x80000000);
    private const int WsVisible = 0x10000000;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const int MonitorDefaultToNearest = 2;
    private const int MonitorInfoPrimary = 1;
    private const int HtLeft = 10;
    private const int DwmWindowCornerPreferenceAttribute = 33;
    private const int DwmWindowCornerPreferenceDoNotRound = 1;
    private const int WmWindowPosChanged = 0x0047;
    private const uint AbmNew = 0x00000000;
    private const uint AbmRemove = 0x00000001;
    private const uint AbmQueryPos = 0x00000002;
    private const uint AbmSetPos = 0x00000003;
    private const uint AbmWindowPosChanged = 0x00000009;
    private const long AbnPosChanged = 0x00000001;
    private const uint AbeRight = 2;
    private const uint WineventOutOfContext = 0x0000;
    private const uint WineventSkipOwnProcess = 0x0002;
    private const uint EventSystemForeground = 0x0003;
    private const uint EventSystemMoveSizeEnd = 0x000B;
    private const uint EventSystemMinimizeEnd = 0x0017;
    private const uint EventObjectShow = 0x8002;
    private const uint EventObjectLocationChange = 0x800B;
    private const int ObjIdWindow = 0;
    private const int ChildIdSelf = 0;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;
    private static readonly IntPtr HwndTopMost = new(-1);
    private static readonly IntPtr HwndNoTopMost = new(-2);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfo", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GetMonitorInfoEx(IntPtr hMonitor, ref MonitorInfoEx lpmi);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumDisplayMonitors(
        IntPtr hdc,
        IntPtr lprcClip,
        MonitorEnumProc lpfnEnum,
        IntPtr dwData);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("shell32.dll", SetLastError = true)]
    private static extern UIntPtr SHAppBarMessage(uint dwMessage, ref AppBarData pData);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool MoveWindow(IntPtr hWnd, int x, int y, int nWidth, int nHeight, bool repaint);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate lpfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    private delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    private delegate bool MonitorEnumProc(
        IntPtr hMonitor,
        IntPtr hdcMonitor,
        ref NativeRect lprcMonitor,
        IntPtr dwData);

    private readonly record struct RectDips(double Left, double Top, double Width, double Height)
    {
        public double Right => Left + Width;
    }

    private readonly struct MonitorSnapshot
    {
        public MonitorSnapshot(IntPtr handle, NativeRect monitor, NativeRect work, string? deviceName, bool isPrimary)
        {
            Handle = handle;
            Monitor = monitor;
            Work = work;
            DeviceName = deviceName ?? "";
            IsPrimary = isPrimary;
        }

        public IntPtr Handle { get; }
        public NativeRect Monitor { get; }
        public NativeRect Work { get; }
        public string DeviceName { get; }
        public bool IsPrimary { get; }

        public bool IsEmpty => Handle == IntPtr.Zero
                               && string.IsNullOrEmpty(DeviceName)
                               && Work.Left == 0
                               && Work.Top == 0
                               && Work.Right == 0
                               && Work.Bottom == 0
                               && !IsPrimary;
    }

    private static int GetSignedLoWord(IntPtr value)
    {
        return unchecked((short)((long)value & 0xffff));
    }

    private static int GetSignedHiWord(IntPtr value)
    {
        return unchecked((short)(((long)value >> 16) & 0xffff));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public int Size;
        public IntPtr WindowHandle;
        public int CallbackMessage;
        public uint Edge;
        public NativeRect Rect;
        public IntPtr Param;

        public static AppBarData Create(IntPtr hwnd)
        {
            return new AppBarData
            {
                Size = Marshal.SizeOf<AppBarData>(),
                WindowHandle = hwnd
            };
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;

        public static MonitorInfo Create()
        {
            return new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfoEx
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        public static MonitorInfoEx Create()
        {
            return new MonitorInfoEx
            {
                Size = Marshal.SizeOf<MonitorInfoEx>(),
                DeviceName = string.Empty
            };
        }
    }
}
