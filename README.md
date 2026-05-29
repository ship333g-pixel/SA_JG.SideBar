# SA JG-SideBar

This is my first project: a standalone sidebar for Windows 10/11, inspired by the discontinued Microsoft Edge Sidebar.

It includes everything needed to run it, including the .NET Desktop Runtime. It features a useful toolbar with Fix/auto-hide, split/auto-align, Refresh, Open in browser, Switch monitor, mobile/desktop browsing mode, bookmark saving, and other sidebar-focused controls. Ever since the Edge sidebar was withdrawn, I wanted to make my own version, given that I found it very useful; objectively, I think this sidebar surpasses it. I have not found any bugs as of now.

## Features

- Windows-only standalone WPF app.
- Embedded Microsoft WebView2 browser; Microsoft Edge does not need to be open.
- Persistent right-side bookmark rail with icon-only bookmarks.
- Bookmark limit of 30 items.
- Long-press and drag bookmarks to reorder them.
- Right-click a bookmark to remove it.
- Triple-click a bookmark to reset it to its original URL.
- Per-bookmark WebView cache so pages do not reload unnecessarily while switching.
- Persistent WebView2 user profile for sessions, cookies, storage, and sign-ins.
- Auto-hide browser panel while keeping the rail visible.
- Split/auto-align mode for sharing monitor space with another active window.
- Refresh the active web page from the toolbar.
- Resizable browser panel from the left edge.
- Switch monitor support.
- Open the active web page in the default browser.
- Web popups and new-window requests are kept inside the active sidebar WebView.
- Mobile site mode by default, with desktop mode toggle.
- Installer includes the .NET Desktop Runtime and checks/install Microsoft Edge WebView2 Runtime if needed.

## Gallery

![YouTube running in SA JG-SideBar mobile mode](docs/images/youtube-mobile-sidebar.png)

![DeepL running in SA JG-SideBar with split layout](docs/images/deepl-split-sidebar.png)

## Requirements

- Windows 10 or Windows 11.
- x64 system.
- Internet access may be required during installation only if Microsoft Edge WebView2 Runtime is not already installed.

## Install

Download `SAJGSidebar.exe` from the latest GitHub Release and run it.

The installer copies the app to:

```text
%LocalAppData%\Programs\SA JG-SideBar
```

It also creates a desktop shortcut and configures the sidebar to start with Windows.

## Build From Source

```powershell
.\.dotnet-sdk\dotnet.exe restore '.\SA JG-SideBar.sln' --configfile .\NuGet.config
.\.dotnet-sdk\dotnet.exe publish '.\src\SAJGSideBar\SA JG-SideBar.csproj' -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true --configfile .\NuGet.config
```

The published application is created under:

```text
src\SAJGSideBar\bin\Release\net8.0-windows10.0.19041.0\win-x64\publish\
```

## Privacy And Local Data

SA JG-SideBar does not upload bookmarks, settings, profile data, cookies, favicons, browsing state, or credentials to any custom server.

Web sessions are intentionally persisted locally because staying signed in across app restarts is a core requirement. Local app data is stored under:

```text
%AppData%\SA JG-SideBar
```

## Technical Details

- Language: C#.
- UI framework: WPF.
- Runtime: .NET 8 for Windows.
- Browser engine: Microsoft WebView2.
- Native Windows integration: AppBar/work-area reservation, monitor-aware layout, window docking, and maximized-window handling.

For a full technical specification, see [SAJGSidebar_specs.md](SAJGSidebar_specs.md).

## License

MIT License.
