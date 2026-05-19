$ErrorActionPreference = "Stop"

$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$publishDir = Join-Path $projectRoot "src\SAJGSideBar\bin\Release\net8.0-windows10.0.19041.0\win-x64\publish"
$sourceExe = Join-Path $publishDir "SA JG-SideBar.exe"
$installDir = Join-Path $env:LOCALAPPDATA "Programs\SA JG-SideBar"
$legacyInstallDir = Join-Path $env:LOCALAPPDATA "Programs\EdgeStandaloneSidebar"
$desktopShortcut = Join-Path ([Environment]::GetFolderPath("Desktop")) "SA JG-SideBar.lnk"
$legacyDesktopShortcut = Join-Path ([Environment]::GetFolderPath("Desktop")) "Edge Standalone Sidebar.lnk"
$startupShortcut = Join-Path ([Environment]::GetFolderPath("Startup")) "SA JG-SideBar.lnk"
$legacyStartupShortcut = Join-Path ([Environment]::GetFolderPath("Startup")) "Edge Standalone Sidebar.lnk"

if (-not (Test-Path $sourceExe)) {
    throw "No se encontro SA JG-SideBar.exe. Ejecuta primero la publicacion indicada en README.md."
}

function Send-SidebarExitSignal {
    try {
        $client = [System.IO.Pipes.NamedPipeClientStream]::new(".", "SA JG-SideBar.Launch", [System.IO.Pipes.PipeDirection]::Out)
        $client.Connect(800)
        $payload = [System.Text.Encoding]::UTF8.GetBytes("exit")
        $client.Write($payload, 0, $payload.Length)
        $client.Flush()
        $client.Dispose()
        Start-Sleep -Milliseconds 1200
    }
    catch {
        # Older installed builds did not understand the exit signal; fall back below.
    }
}

New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Send-SidebarExitSignal
Get-Process "SA JG-SideBar" -ErrorAction SilentlyContinue | Stop-Process -Force
Get-Process SAJGSideBar -ErrorAction SilentlyContinue | Stop-Process -Force
Get-Process EdgeStandaloneSidebar -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
Copy-Item -Path (Join-Path $publishDir "*") -Destination $installDir -Recurse -Force
Remove-Item -LiteralPath $legacyDesktopShortcut -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $legacyStartupShortcut -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $legacyInstallDir -Recurse -Force -ErrorAction SilentlyContinue

$installedExe = Join-Path $installDir "SA JG-SideBar.exe"
$shell = New-Object -ComObject WScript.Shell

$shortcut = $shell.CreateShortcut($desktopShortcut)
$shortcut.TargetPath = $installedExe
$shortcut.WorkingDirectory = $installDir
$shortcut.Description = "SA JG-SideBar"
$shortcut.Save()

$startup = $shell.CreateShortcut($startupShortcut)
$startup.TargetPath = $installedExe
$startup.WorkingDirectory = $installDir
$startup.Description = "SA JG-SideBar"
$startup.Save()

Write-Host "Instalacion completada."
Write-Host "Ejecutable: $installedExe"
Write-Host "Acceso directo: $desktopShortcut"
Write-Host "Inicio con Windows: $startupShortcut"
