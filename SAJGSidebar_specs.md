# SA JG-SideBar Technical Specifications

## Summary

Build a Windows-only standalone sidebar application named **SA JG-SideBar**. The app must clone the essential behavior of the discontinued Microsoft Edge standalone sidebar while remaining independent from Microsoft Edge windows. Use **C#**, **WPF**, **.NET 8 for Windows**, and **Microsoft WebView2**. The app is a borderless, topmost, right-edge sidebar composed of a persistent vertical bookmark rail on the far right and an expandable WebView2 browser panel to its left. The rail stays attached to the selected monitor edge. Screen-space reservation is hybrid: the app first attempts native Windows AppBar registration through `SHAppBarMessage`, and when that fails on a secondary monitor it applies a reversible per-monitor `SPI_SETWORKAREA` fallback so Chromium/Electron/Codex, Edge, Chrome, Explorer, Word, Notepad, and other maximized windows all calculate their maximized size against the same reduced work area used by Windows taskbars. A maximized-window guard then performs a light `ShowWindow(SW_MAXIMIZE)` refresh for Chromium-class windows if they were already maximized before the work-area change, and uses region clipping only as a last visual fallback. The app never reads or writes desktop icon positions. The browser panel can auto-hide, resize from its left edge, split available monitor space with other windows, and switch between monitors.

The top toolbar contains two left-aligned controls, Fix and Split, followed by a centered toolbar group containing Back, Forward, Mobile/Desktop toggle, Refresh, Open New Website, Open in Browser, Switch Monitor, Save Bookmark, Info, and Close. The bookmark rail shows only icons, no text. Clicking a bookmark opens or reveals its associated cached WebView. Right-click removes a bookmark. Long-press and drag reorders bookmarks. Triple-click resets a bookmark to its original URL. The `+` button opens a URL prompt for a temporary page; the bookmark button saves the active page permanently, including its current favicon. Saved bookmarks are capped at 30 and persist in JSON. Web sessions, cookies, storage, passwords/autofill preferences, and last visited bookmark URLs persist under `%AppData%\SA JG-SideBar`. The application uses a dedicated WebView2 user data folder, disables WebView2 tracking prevention to reduce login breakage for embedded web apps, and migrates legacy profile data from older app names. The executable and WPF window use the bundled `JG_sidebar_logo.ico` icon.

## Language, Frameworks, Libraries, and Dependencies

- **Language:** C# with nullable reference types enabled.
- **Runtime and UI framework:** .NET 8, WPF, target framework `net8.0-windows10.0.19041.0`.
- **Browser engine:** `Microsoft.Web.WebView2` package version `1.0.3912.50`.
- **Native Windows integration:** P/Invoke calls to `user32.dll`, `shell32.dll`, `dwmapi.dll`, and `kernel32.dll`.
- **Project output:** `win-x64` Windows executable named `SA JG-SideBar.exe`; the release command can publish it as a self-contained single-file build for distribution.
- **Primary project file:** `src/SAJGSideBar/SA JG-SideBar.csproj`.
- **Installer scripts:** `Install-SA-JG-SideBar.ps1` and `Uninstall-SA-JG-SideBar.ps1`.
- **Application icon:** `src/SAJGSideBar/Assets/JG_sidebar_logo.ico`, generated from the transparent PNG logo and assigned through `ApplicationIcon` plus the WPF `Window.Icon`.

## Architecture

### Main Application Shell

- `App.xaml` and `App.xaml.cs` define the WPF application lifecycle.
- Startup enforces a single running instance through a named mutex and named pipe.
- If a second launch occurs, it signals the existing instance to reveal and expand itself instead of starting another window.
- The same named pipe accepts an internal `exit` message so the installer can close a running sidebar cleanly and let it restore any temporary work-area reservation before replacing files.
- Stale legacy processes named `SA JG-SideBar`, `SAJGSideBar`, or `EdgeStandaloneSidebar` can be terminated during recovery from a broken single-instance state.

### Main Window

- `MainWindow.xaml` defines the visual shell:
  - Borderless WPF `Window`.
  - `Topmost=true`.
  - `ShowInTaskbar=false`.
  - Right rail fixed at 48 device-independent pixels.
  - Browser panel placed to the left of the rail.
  - 36-pixel top toolbar.
  - Hidden native window caption via `WindowChrome`.
- `MainWindow.xaml.cs` owns browser creation, bookmark interactions, auto-hide, split layout, monitor placement, native resize handling, AppBar/work-area rail reservation, WebView2 configuration, and persistence coordination.

### Data Models

- `SidebarBookmark`
  - `Title`: display tooltip text.
  - `Url`: original permanent bookmark URL, used for reset.
  - `CurrentUrl`: last visited URL for resume across app restarts.
  - `IconUrl`: local favicon path or remote fallback favicon URL.
  - Implements `INotifyPropertyChanged` so UI updates when values change.
- `SidebarSettings`
  - `ExpandedWidth`: last manually chosen expanded width.
  - `AutoHideEnabled`: persisted auto-hide state.
  - `IsPinned`: persisted Split state.
  - `MonitorDeviceName`: selected monitor.
  - `AppliedPermanentRailWidthReduction`: one-time migration flag for the reduced rail/sidebar width.

### Persistence Services

- `AppPaths`
  - Centralizes app data location.
  - Uses `%AppData%\SA JG-SideBar`.
  - Migrates from legacy `%AppData%\EdgeStandaloneSidebar` if the new folder is empty.
  - Provides best-effort directory copy used by bookmark/settings/profile migration.
- `BookmarkStore`
  - Persists bookmarks to `%AppData%\SA JG-SideBar\bookmarks.json`.
  - Uses indented JSON and atomic temp-file replacement.
  - Retries reads/writes to tolerate transient locks.
  - Provides default bookmarks only when no bookmark file exists.
- `SidebarSettingsStore`
  - Persists settings to `%AppData%\SA JG-SideBar\settings.json`.
  - Uses the same retry and replace strategy as bookmarks.

### Native Window Services

- `WindowDockService`
  - Enumerates top-level windows with `EnumWindows`.
  - Filters out desktop/taskbar windows and minimized windows.
  - Limits docking to windows on the same monitor as the sidebar.
  - Saves original placement before changing a window.
  - Restores all affected windows when Split is disabled or the app closes.
  - Restores maximized windows before resizing during explicit Split mode, because many custom-framed windows ignore direct `SetWindowPos` while maximized.
- `WorkAreaReservationService`
  - Provides the final effective rail-reservation fallback for monitors where public AppBar registration does not update `rcWork`.
  - Uses `SystemParametersInfo(SPI_SETWORKAREA)` with no broadcast flag to set the selected monitor's work area to `monitorWork.Left..railLeft`.
  - Restores the monitor work area when the app closes, when native AppBar reservation becomes effective, or when the sidebar moves to another monitor.
  - Reconstructs the restore work area from visible Windows taskbar windows (`Shell_TrayWnd` and `Shell_SecondaryTrayWnd`) so the user's taskbar reservation is preserved.
  - Does not inspect, save, move, or repair desktop icons.
- `MaximizedWindowRailGuardService`
  - Enumerates maximized top-level windows only on the selected monitor.
  - Lets standard Win32 windows be resized with `SetWindowPos` if they still overlap the rail.
  - Detects Chromium/Electron/Codex windows by `Chrome_WidgetWin_*`.
  - For Chromium-class windows, calls `ShowWindow(SW_MAXIMIZE)` to force recalculation against the updated work area without modifying `WS_MAXIMIZE`, window styles, or restore placement.
  - Uses `SetWindowRgn` clipping only as a last visual fallback if a Chromium-class window still overlaps after the maximize refresh.

## Functional Rules

### Placement and Monitor Behavior

- The sidebar is always aligned to the right edge of the selected monitor.
- It never intentionally floats away from the right edge.
- The selected monitor is persisted by device name.
- The Switch Monitor button cycles through available monitors and repositions the sidebar.
- Split actions only affect windows on the monitor where the sidebar is currently located.
- When switching monitors, the previous monitor's fallback work-area reservation is restored before attempting reservation on the new monitor.

### Rail Behavior

- The rail is 48 device-independent pixels wide.
- The rail is always on the far right.
- Bookmark icons are 22x22 inside 38x34 buttons.
- Bookmark count is limited to 30.
- Overflow bookmarks are accessible by mouse wheel scrolling.
- The rail itself remains visible even when the browser panel auto-hides.
- The rail reserves maximize space through native AppBar registration when Windows accepts it.
- If native AppBar registration is ineffective on a secondary monitor, the app applies a reversible per-monitor `SPI_SETWORKAREA` fallback so maximized windows stop at the rail.
- The app does not touch desktop icon positions; it relies only on Windows work-area/maximize behavior and restores its fallback reservation on clean close.

### Browser Panel Behavior

- The default expanded width is derived from prior width settings and clamped to a safe minimum.
- The browser panel can be resized from the left edge.
- Resize updates are persisted.
- If Split is active, resizing the browser panel also resizes affected windows on the same monitor.
- Collapsed width equals the rail width.

### Auto-hide

- Auto-hide is controlled by the toolbar `<>` button.
- When enabled, the browser panel collapses after the cursor leaves the sidebar.
- Current delay: `650 ms`.
- Cursor state is checked every `80 ms`.
- Auto-hide only expands/collapses the browser panel; it does not dynamically resize external windows during hover.
- Explicit Split activation expands the web panel first before docking windows.

### Split

- The Split button divides the selected monitor area between the active sidebar browser panel and other eligible windows.
- It stores original external window placement before changing it.
- It excludes desktop windows, WorkerW, Progman, primary/secondary taskbars, invisible windows, and minimized windows.
- On Split off or close, modified windows are restored.
- Split is compatible with normal Win32 apps and many custom-framed windows through a restore-then-resize strategy.
- Split is separate from the permanent rail reservation; rail reservation affects maximized bounds, while Split actively lays out eligible windows beside the expanded web panel.

### Top Toolbar Buttons

- **Fix:** left-aligned pin button that toggles browser panel auto-hide/fixed behavior.
- **Split:** left-aligned button that toggles monitor layout splitting for eligible windows.
- **Back:** navigates backward in the current WebView history.
- **Forward:** navigates forward in the current WebView history.
- **Mobile/Desktop:** toggles the active browser between mobile and desktop user agents and reloads the URL through mobile/desktop URL normalization.
- **Refresh:** reloads the active WebView.
- **Open New Website:** opens the URL prompt and loads a temporary WebView.
- **Open in Browser:** opens the active page URL in the default external browser.
- **Switch Monitor:** moves the sidebar to the next available monitor.
- **Save Bookmark:** saves the active page as a permanent bookmark.
- **Info:** grey relief button. Tooltip lists hidden actions.
- **Close:** grey relief button that closes the application.

### Bookmark Rules

- Clicking a bookmark reveals its cached WebView if it exists, or creates a new WebView if not.
- Right-click deletes the bookmark and disposes its cached WebView.
- Long-press and drag reorders bookmarks.
- Triple-click navigates the bookmark back to its original `Url`.
- Saved favicon paths are immutable unless the bookmark is deleted and recreated.
- `Url` remains the original bookmark target.
- `CurrentUrl` is updated on navigation and used to resume the last web state after restart.
- A temporary page becomes permanent only when the Save Bookmark button is pressed.

### WebView2 Rules

- All WebView2 instances share the same `CoreWebView2Environment`.
- User data folder: `%AppData%\SA JG-SideBar\WebView2Profile`.
- Legacy user data is migrated from older folders when possible.
- Autofill and password autosave are enabled.
- Tracking prevention is disabled at environment/profile level to reduce login/session breakage in embedded web apps.
- DevTools and default context menus remain enabled.
- Each bookmark has its own cached `WebView2` instance while the app is running.
- WebView visibility is toggled instead of recreating controls when switching bookmarks.
- `NewWindowRequested` is handled so popup/new-window navigation stays inside the active sidebar WebView.

### URL and Mobile Mode Rules

- URLs are normalized to `https://` if no scheme is provided.
- Mobile mode is the default for new bookmark and temporary browser loads.
- YouTube and Facebook receive explicit mobile host conversion:
  - `youtube.com` / `www.youtube.com` -> `m.youtube.com`
  - `facebook.com` / `www.facebook.com` -> `m.facebook.com`
- Desktop mode reverses supported mobile hosts.
- Query parameters known to force desktop/app views, such as `app`, `desktop`, and `persist_app`, are removed during URL normalization.

## Security and Privacy Review

- The source code contains no hard-coded API keys, passwords, tokens, OAuth secrets, or personal credentials.
- Web session data is stored only in the user's local WebView2 profile under `%AppData%\SA JG-SideBar\WebView2Profile`.
- The app does not upload bookmarks, settings, profile data, cookies, favicons, or browsing state to any custom server.
- Default remote favicon fallback uses Google's public favicon service only when no local favicon was captured.
- The installer writes only to `%LocalAppData%\Programs\SA JG-SideBar`, Desktop shortcuts, and Startup shortcuts.
- The installer first sends a clean `exit` message through the named pipe before force-stopping older/stuck processes, allowing current builds to restore temporary work-area reservations before replacement.
- The app intentionally persists web credentials/cookies because persistent login is a core requirement.
- The repository should not include a user's live `%AppData%\SA JG-SideBar` folder, WebView2 profile, or generated bookmark JSON when distributed.
- The final rail reservation design does not read, write, or reposition desktop icons.
- Because `SPI_SETWORKAREA` is a shell setting, abnormal process termination can temporarily leave the fallback work area reduced until the app is relaunched, closed cleanly, Explorer refreshes it, or Windows restarts. Normal app close and the final installer path restore it.

## Compatibility

- Target framework `net8.0-windows10.0.19041.0` supports Windows 10 version 2004 or later and Windows 11.
- The WebView2 runtime is required. It is normally present on Windows 11 and many Windows 10 systems with Microsoft Edge installed.
- The published app is self-contained for .NET, so target PCs do not need the .NET runtime installed.
- The native APIs used are standard Win32 APIs available on Windows 10/11.
- Multi-monitor behavior relies on Win32 monitor enumeration and device names.
- Secondary-monitor Chromium/Electron compatibility relies on public `SPI_SETWORKAREA` behavior documented for multi-monitor work areas.
- The app is Windows-only by design.

## Implemented Techniques That Worked

- **WPF + WebView2:** provided native Windows window control plus Chromium rendering without requiring Edge to be open.
- **Dedicated WebView2 user data folder:** preserved sessions and cookies across app restarts.
- **Per-bookmark WebView cache:** avoided unnecessary reloads during same-session bookmark switching.
- **Current URL persistence:** improved continuity after closing and reopening the app.
- **Native AppBar reservation where effective:** uses the same Windows shell concept as the taskbar so standard windows maximize against the rail.
- **Per-monitor `SPI_SETWORKAREA` fallback:** solved the final secondary-monitor bug where AppBar registration did not update `rcWork`; Chromium/Electron/Codex, Chrome, Edge, and standard Win32 apps now maximize before the rail.
- **Chromium maximize refresh:** calling `ShowWindow(SW_MAXIMIZE)` after the work-area fallback makes already-maximized Chromium-class windows recalculate their bounds without modifying window styles or breaking restore buttons.
- **Restore-before-resize window docking:** improved Split compatibility with Edge, Electron, Chromium, and custom-framed apps.
- **Monitor handle filtering:** prevented Split from affecting windows on other monitors.
- **Top toolbar SVG-like Path icons in XAML:** avoided external icon dependencies while matching the desired blue/purple gradient style.

## Discarded or Replaced Approaches

- **Address bar navigation:** removed because fixed bookmarks must remain permanent app/site anchors.
- **Bottom rail control buttons:** moved to the top toolbar to avoid duplicate controls and free rail space.
- **Dynamic favicon replacement:** discarded because saved bookmark icons must remain stable after creation.
- **Single shared browser for all bookmarks:** replaced by per-bookmark cached WebViews to preserve in-session state.
- **Manual text buttons:** replaced by compact icon buttons for density and visual parity with the desired sidebar behavior.
- **Registry-based system toggles:** rejected for Night Light/Dark Mode because compatibility risk outweighed the feature value.
- **PowerToys-dependent dark-mode shortcut:** rejected because the app should not require PowerToys on target machines.
- **Pure manual window resizing for Split:** replaced by native `EnumWindows`/`SetWindowPos` docking so Split can adjust external windows automatically.
- **AppBar-only rail reservation:** worked on the primary monitor and for many standard apps, but did not reliably reserve `rcWork` on the user's secondary monitor arrangement.
- **Post-maximize `SetWindowPos` only:** worked for Explorer, Word, Notepad, and many standard apps, but Chromium/Electron/Codex often ignored or reverted it while maximized.
- **Fake maximized Chromium windows using `WS_MAXIMIZE` style changes:** rejected after testing because it caused window trembling loops, duplicated caption buttons, and broke the native restore button.
- **`SetWindowRgn` as the main Chromium fix:** retained only as a last visual fallback because clipping can hide overlap but does not make Chromium truly calculate against the rail like the Windows taskbar does.
- **Desktop icon capture/restore:** discarded because the final app should be independent of desktop icon positions rather than trying to repair them after work-area changes.

## Build and Install

Build and publish:

```powershell
.\.dotnet-sdk\dotnet.exe publish '.\src\SAJGSideBar\SA JG-SideBar.csproj' -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true --configfile .\NuGet.config
```

Install:

```powershell
.\Install-SA-JG-SideBar.ps1
```

Uninstall:

```powershell
.\Uninstall-SA-JG-SideBar.ps1
```

## Distribution Notes

- Include the source project, installer scripts, `NuGet.config`, and app icon assets.
- Do not include local `bin`, `obj`, live WebView2 profile folders, `%AppData%` data, or personal backup folders.
- A clean target machine should create its own `%AppData%\SA JG-SideBar` folder at first run.
