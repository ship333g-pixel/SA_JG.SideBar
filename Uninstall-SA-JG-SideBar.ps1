$ErrorActionPreference = "Stop"

$installDir = Join-Path $env:LOCALAPPDATA "Programs\SA JG-SideBar"
$legacyInstallDir = Join-Path $env:LOCALAPPDATA "Programs\EdgeStandaloneSidebar"
$desktopShortcut = Join-Path ([Environment]::GetFolderPath("Desktop")) "SA JG-SideBar.lnk"
$legacyDesktopShortcut = Join-Path ([Environment]::GetFolderPath("Desktop")) "Edge Standalone Sidebar.lnk"
$startupShortcut = Join-Path ([Environment]::GetFolderPath("Startup")) "SA JG-SideBar.lnk"
$legacyStartupShortcut = Join-Path ([Environment]::GetFolderPath("Startup")) "Edge Standalone Sidebar.lnk"

Remove-Item -LiteralPath $desktopShortcut -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $legacyDesktopShortcut -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $startupShortcut -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $legacyStartupShortcut -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $installDir -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $legacyInstallDir -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "SA JG-SideBar desinstalada."
